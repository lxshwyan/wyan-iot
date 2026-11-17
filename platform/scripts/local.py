#!/usr/bin/env python3
"""Local PostgreSQL + API + Console, without building business container images."""
import argparse
import hashlib
import io
import json
import os
import base64
import re
from pathlib import Path
import secrets
import shutil
import signal
import socket
import subprocess
import tarfile
import tempfile
import time
import urllib.request
import urllib.error
import urllib.parse

ROOT = Path(__file__).resolve().parents[2]
STATE = Path(os.environ.get('IOT_LOCAL_STATE_DIR', str(ROOT / '.local' / 'iot'))).expanduser().resolve()
PREFIX = 'wyan-iot-local-' + hashlib.sha256(str(STATE).encode()).hexdigest()[:8]
PG = PREFIX + '-postgres'
API = PREFIX + '-api'
GATEWAY = PREFIX + '-gateway'
NETWORK = PREFIX + '-network'
DATABASE = 'iot_platform'
RECORDED = json.loads((STATE / 'instance.json').read_text()) if (STATE / 'instance.json').exists() else {}
API_PORT = int(os.environ.get('IOT_LOCAL_API_PORT', str(RECORDED.get('apiPort', 5083))))
CONSOLE_PORT = int(os.environ.get('IOT_LOCAL_CONSOLE_PORT', str(RECORDED.get('consolePort', 5183))))
POSTGRES_IMAGE = 'postgres:17@sha256:538bdb8c6b278f2f09070a4d79f04a83363a795ed23ec0d92d6b70cabc398eae'
RUNTIME_IMAGE = 'mcr.microsoft.com/dotnet/aspnet:10.0'


def doctor():
    """Check tools without creating state, containers, volumes or credentials."""
    problems = []
    if os.name != 'posix':
        problems.append('本地启动器需要 macOS/Linux；Windows 请在 WSL2 内运行。')
    for command in ('node', 'pnpm', 'docker'):
        if not shutil.which(command):
            problems.append(f'缺少 {command}。')
            continue
        result = subprocess.run([command, '--version'], capture_output=True, text=True)
        version = result.stdout.strip()
        if result.returncode:
            problems.append(f'{command} 无法运行。')
        elif command == 'node' and not version.startswith('v26.'):
            problems.append('需要 Node.js 26。')
        elif command == 'pnpm' and version != '11.9.0':
            problems.append('需要 pnpm 11.9.0：npm install --global pnpm@11.9.0')
        else:
            print(f'OK {command}: {version}')
    if shutil.which('docker'):
        result = subprocess.run(['docker', 'info', '--format', '{{.OSType}}'], capture_output=True, text=True)
        if result.returncode or result.stdout.strip() != 'linux':
            problems.append('Docker 尚未启动或未使用 Linux 容器。')
        else:
            print('OK Docker Linux daemon')
    if not 1024 <= API_PORT <= 65535 or not 1024 <= CONSOLE_PORT <= 65535 or API_PORT == CONSOLE_PORT:
        problems.append('API 和 Console 需要两个不同的 1024–65535 端口。')
    print('本地构建需要 npm、NuGet 与官方容器镜像网络；.NET 10 SDK 可由容器提供。')
    if problems:
        raise RuntimeError('\n'.join(problems))


def prepare():
    if STATE == Path('/') or STATE == Path.home():
        raise RuntimeError('本地状态目录不能是根目录或用户主目录。')
    STATE.mkdir(parents=True, exist_ok=True)
    STATE.chmod(0o700)
    for name in ('keys', 'backups', 'runtime', 'drivers', 'edge'):
        if (STATE / name).is_symlink():
            raise RuntimeError('本地状态子目录不能是符号链接。')
        (STATE / name).mkdir(exist_ok=True)
        (STATE / name).chmod(0o700)


def run(args, *, capture=False, stdin=None, stdout=None, env=None, check=True):
    with (STATE / 'local.log').open('ab') as log:
        result = subprocess.run(args, cwd=ROOT, stdin=stdin, stdout=subprocess.PIPE if capture else stdout or log,
                                stderr=log, env=env, check=False)
    if check and result.returncode:
        raise RuntimeError(f'本地操作失败（{args[0]}），日志保存在 {STATE / "local.log"}。')
    return result.stdout.decode().strip() if capture else result.returncode


def container(name):
    raw = run(['docker', 'inspect', '--format', '{{json .Config.Labels}}', name], capture=True, check=False)
    if not raw:
        return False
    if json.loads(raw).get('io.wyan.iot.local.state') != str(STATE):
        raise RuntimeError(f'容器{name}不属于此本地实例，已保留。')
    return True


def wait_url(url, timeout=45):
    until = time.monotonic() + timeout
    while time.monotonic() < until:
        try:
            with urllib.request.urlopen(url, timeout=2) as response:
                if response.status == 200:
                    return
        except (OSError, TimeoutError):
            pass
        time.sleep(.5)
    raise RuntimeError(f'本地服务未能就绪：{url}；请查看 {STATE / "local.log"}。')


def ensure_postgres():
    if not (STATE / 'postgres-password').exists():
        descriptor = os.open(STATE / 'postgres-password', os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
        with os.fdopen(descriptor, 'w') as target:
            target.write(secrets.token_hex(32))
    if run(['docker', 'network', 'inspect', NETWORK], check=False):
        run(['docker', 'network', 'create', NETWORK])
    if container(PG):
        run(['docker', 'start', PG])
    else:
        run(['docker', 'run', '-d', '--name', PG, '--network', NETWORK,
             '--label', 'io.wyan.iot.local.state=' + str(STATE),
             '-e', 'POSTGRES_DB=' + DATABASE, '-e', 'POSTGRES_USER=iot_platform',
             '-e', 'POSTGRES_PASSWORD_FILE=/run/secrets/postgres-password',
             '-v', f'{STATE / "postgres-password"}:/run/secrets/postgres-password:ro',
             '-v', PREFIX + '-data:/var/lib/postgresql/data', POSTGRES_IMAGE])
    for _ in range(60):
        # The image's first-run bootstrap server accepts Unix sockets before it
        # shuts down. Only the final server listens on TCP; don't race that exit.
        if run(['docker', 'exec', PG, 'pg_isready', '-h', '127.0.0.1', '-U', 'iot_platform', '-d', DATABASE], check=False) == 0:
            break
        time.sleep(.5)
    else:
        raise RuntimeError('本地PostgreSQL未能就绪。')


def env_file():
    password = (STATE / 'postgres-password').read_text().strip()
    values = {
        'ASPNETCORE_ENVIRONMENT': 'Development', 'ASPNETCORE_HTTP_PORTS': '8080',
        'Persistence__Provider': 'PostgreSql', 'DataProtection__KeysPath': '/keys',
        'Identity__Provider': 'Development', 'Identity__DevelopmentSubject': 'development-admin',
        'Workers__Enabled': 'true', 'Workers__CommandsEnabled': 'false', 'Commands__Transport': 'Disabled',
        'ConnectionStrings__PlatformDatabase': f'Host={PG};Port=5432;Database={DATABASE};Username=iot_platform;Password={password};GSS Encryption Mode=Disable',
    }
    policy_file = STATE / 'driver-policy.json'
    if policy_file.exists():
        policy = json.loads(policy_file.read_text())
        keys = policy.get('trustedPublicKeys', {})
        tenant_ids = policy.get('tenantIds', [])
        if not isinstance(keys, dict) or not isinstance(tenant_ids, list):
            raise RuntimeError('driver-policy.json格式无效。')
        for key, value in keys.items():
            if not re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]{0,127}', key) or not isinstance(value, str):
                raise RuntimeError('签名者ID或公钥格式无效。')
            try:
                base64.b64decode(value, validate=True)
            except ValueError:
                raise RuntimeError('受信公钥需为SubjectPublicKeyInfo DER的Base64文本。')
            values['Drivers__TrustedKeys__' + key] = value
        import uuid
        for index, tenant_id in enumerate(tenant_ids):
            values[f'Drivers__UpdateTenantIds__{index}'] = str(uuid.UUID(tenant_id))
        if keys and tenant_ids:
            values['Drivers__AllowRemoteUpdates'] = 'true'
            values['Drivers__ManagedDirectory'] = '/drivers'
    path = STATE / 'api.env'
    descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(descriptor, 'w') as target:
        target.write('\n'.join(key + '=' + value for key, value in values.items()) + '\n')
    return path


def stop_console():
    record = STATE / 'console.pid'
    if not record.exists():
        return
    pid = int(record.read_text())
    try:
        command = subprocess.run(['ps', '-p', str(pid), '-o', 'command='], capture_output=True, text=True).stdout
        if '@iot-platform/console' not in command or 'preview' not in command or os.getpgid(pid) != pid:
            return
        os.killpg(pid, signal.SIGTERM)
    except ProcessLookupError:
        pass
    record.unlink(missing_ok=True)


def stop_app():
    stop_console()
    if container(GATEWAY):
        run(['docker', 'stop', GATEWAY])
    if container(API):
        run(['docker', 'stop', API])


def counts(database=DATABASE, tables=None):
    if tables is None:
        tables = json.loads(run(['docker', 'exec', PG, 'psql', '-U', 'iot_platform', '-d', database, '-At', '-c',
                                 "SELECT coalesce(json_agg(tablename ORDER BY tablename),'[]') FROM pg_tables WHERE schemaname='public'"], capture=True))
    pieces = ["SELECT '" + table.replace("'", "''") + "' AS name,count(*) AS n FROM public.\"" + table.replace('"', '""') + "\"" for table in tables]
    if not pieces:
        return {}
    return json.loads(run(['docker', 'exec', PG, 'psql', '-U', 'iot_platform', '-d', database, '-At', '-c',
                           'SELECT json_object_agg(name,n) FROM (' + ' UNION ALL '.join(pieces) + ') totals'], capture=True))


def snapshot_counts(dump):
    target = 'iot_verify_' + secrets.token_hex(6)
    run(['docker', 'exec', PG, 'createdb', '-U', 'iot_platform', target])
    try:
        with dump.open('rb') as source:
            run(['docker', 'exec', '-i', PG, 'pg_restore', '-U', 'iot_platform', '-d', target, '--single-transaction', '--no-owner', '--no-privileges'], stdin=source)
        return counts(target)
    finally:
        run(['docker', 'exec', PG, 'dropdb', '-U', 'iot_platform', target], check=False)


def digest_stream(source):
    digest = hashlib.sha256()
    while True:
        chunk = source.read(1024 * 1024)
        if not chunk:
            return digest.hexdigest()
        digest.update(chunk)


def digest_file(path):
    with path.open('rb') as source:
        return digest_stream(source)


def backup():
    ensure_postgres()
    resume_gateway = container(GATEWAY) and run(['docker', 'inspect', '--format', '{{.State.Running}}', GATEWAY], capture=True) == 'true'
    if resume_gateway:
        run(['docker', 'stop', GATEWAY])
    try:
        path = STATE / 'backups' / ('iot-' + time.strftime('%Y%m%dT%H%M%SZ', time.gmtime()) + '-' + secrets.token_hex(3) + '.tar.gz')
        with tempfile.TemporaryDirectory(dir=STATE) as temporary:
            dump = Path(temporary) / 'database.dump'
            with dump.open('wb') as output:
                run(['docker', 'exec', PG, 'pg_dump', '-U', 'iot_platform', '-d', DATABASE, '-Fc', '--no-owner', '--no-privileges'], stdout=output)
            keys = {item.name: digest_file(item) for item in (STATE / 'keys').glob('*.xml') if item.is_file() and not item.is_symlink()}
            driver_files = {}
            for item in (STATE / 'drivers').rglob('*'):
                if item.is_symlink():
                    raise RuntimeError('受管驱动目录含有符号链接，备份已停止。')
                if item.is_file():
                    driver_files[item.relative_to(STATE / 'drivers').as_posix()] = digest_file(item)
            edge_files = {}
            for item in (STATE / 'edge').rglob('*'):
                if item.is_symlink():
                    raise RuntimeError('边缘状态目录含有符号链接，备份已停止。')
                if item.is_file() and item.name != 'edge.lock':
                    edge_files[item.relative_to(STATE / 'edge').as_posix()] = digest_file(item)
            policy = STATE / 'driver-policy.json' 
            manifest = json.dumps({'format': 'wyan-iot-local.v1', 'counts': snapshot_counts(dump), 'keys': keys,
                                   'dumpSha256': digest_file(dump), 'driverFiles': driver_files, 'edgeFiles': edge_files, 'driverPolicyHash': digest_file(policy) if policy.exists() else None}).encode()
            descriptor = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
            with os.fdopen(descriptor, 'wb') as output, tarfile.open(fileobj=output, mode='w:gz') as archive:
                archive.add(dump, arcname='database.dump')
                info = tarfile.TarInfo('manifest.json'); info.size = len(manifest); info.mode = 0o600
                archive.addfile(info, io.BytesIO(manifest))
                for name in keys:
                    archive.add(STATE / 'keys' / name, arcname='keys/' + name)
                for name in edge_files:
                    archive.add(STATE / 'edge' / name, arcname='gateway-edge/' + name)
                for name in driver_files:
                    archive.add(STATE / 'drivers' / name, arcname='gateway-drivers/' + name)
                if policy.exists():
                    archive.add(policy, arcname='driver-policy.json')
        return path
    finally:
        if resume_gateway:
            run(['docker', 'start', GATEWAY])


def verify_or_restore(path, replace=False):
    ensure_postgres()
    with tarfile.open(path, 'r:gz') as archive, tempfile.TemporaryDirectory(dir=STATE) as temporary:
        for entry in archive.getmembers():
            if not entry.isfile() or Path(entry.name).is_absolute() or '..' in Path(entry.name).parts or '\\' in entry.name:
                raise RuntimeError('备份含有不允许的路径或链接。')
        manifest = json.load(archive.extractfile('manifest.json'))
        if manifest.get('format') != 'wyan-iot-local.v1':
            raise RuntimeError('备份格式不匹配。')
        for name, digest in manifest['keys'].items():
            if Path(name).name != name or hashlib.sha256(archive.extractfile('keys/' + name).read()).hexdigest() != digest:
                raise RuntimeError('备份密钥文件校验失败。')
        for name, digest in manifest.get('driverFiles', {}).items():
            if Path(name).is_absolute() or '..' in Path(name).parts or '\\' in name or digest_stream(archive.extractfile('gateway-drivers/' + name)) != digest:
                raise RuntimeError('受管驱动备份文件校验失败。')
        for name, digest in manifest.get('edgeFiles', {}).items():
            if Path(name).is_absolute() or '..' in Path(name).parts or '\\' in name or digest_stream(archive.extractfile('gateway-edge/' + name)) != digest:
                raise RuntimeError('边缘缓存或密钥备份校验失败。')
        if manifest.get('driverPolicyHash') and digest_stream(archive.extractfile('driver-policy.json')) != manifest['driverPolicyHash']:
            raise RuntimeError('驱动信任配置校验失败。')
        dump = Path(temporary) / 'database.dump'
        with dump.open('wb') as output:
            shutil.copyfileobj(archive.extractfile('database.dump'), output)
        if manifest.get('dumpSha256') and digest_file(dump) != manifest['dumpSha256']:
            raise RuntimeError('数据库备份校验失败。')
        if replace:
            for name in manifest['keys']:
                destination = STATE / 'keys' / name
                if destination.exists() and destination.read_bytes() != archive.extractfile('keys/' + name).read():
                    raise RuntimeError('已有同名密钥与备份不一致，尚未替换数据库。')
            # Validate the entire restore in a separate database before replacing this instance.
            verify_or_restore(path, False)
        target = DATABASE if replace else 'iot_verify_' + secrets.token_hex(6)
        if replace:
            before = backup(); print('恢复前备份：', before)
            stop_app()
        else:
            run(['docker', 'exec', PG, 'createdb', '-U', 'iot_platform', target])
        try:
            with dump.open('rb') as source:
                run(['docker', 'exec', '-i', PG, 'pg_restore', '-U', 'iot_platform', '-d', target, '--clean', '--if-exists', '--single-transaction', '--no-owner', '--no-privileges'], stdin=source)
            actual = counts(target, list(manifest['counts']))
            if actual != manifest['counts']:
                raise RuntimeError('还原后数据数量与备份不一致。')
            if replace:
                for name in manifest['keys']:
                    destination = STATE / 'keys' / name
                    content = archive.extractfile('keys/' + name).read()
                    if destination.exists() and destination.read_bytes() != content:
                        raise RuntimeError('已有同名密钥与备份不一致，已保留现有密钥。')
                    descriptor = os.open(destination, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
                    with os.fdopen(descriptor, 'wb') as output:
                        output.write(content)
            if replace and 'edgeFiles' in manifest:
                edge_staging = Path(temporary) / 'edge'; edge_staging.mkdir(mode=0o700)
                for name in manifest['edgeFiles']:
                    destination = edge_staging / name; destination.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
                    with destination.open('wb') as output:
                        shutil.copyfileobj(archive.extractfile('gateway-edge/' + name), output)
                    destination.chmod(0o600)
                (STATE / 'edge').rename(STATE / 'backups' / ('edge-before-restore-' + secrets.token_hex(6)))
                edge_staging.rename(STATE / 'edge')
            if replace and 'driverFiles' in manifest:
                staging = Path(temporary) / 'drivers'; staging.mkdir(mode=0o700)
                for name in manifest['driverFiles']:
                    destination = staging / name; destination.parent.mkdir(parents=True, exist_ok=True)
                    with destination.open('wb') as output:
                        shutil.copyfileobj(archive.extractfile('gateway-drivers/' + name), output)
                preserved = STATE / 'backups' / ('gateway-before-restore-' + secrets.token_hex(6))
                (STATE / 'drivers').rename(preserved); staging.rename(STATE / 'drivers')
                if 'driverPolicyHash' in manifest and not manifest['driverPolicyHash'] and (STATE / 'driver-policy.json').exists():
                    (STATE / 'driver-policy.json').rename(STATE / 'backups' / ('driver-policy-before-restore-' + secrets.token_hex(6) + '.json'))
                if manifest.get('driverPolicyHash'):
                    content = archive.extractfile('driver-policy.json').read()
                    descriptor = os.open(STATE / 'driver-policy.json', os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
                    with os.fdopen(descriptor, 'wb') as output:
                        output.write(content)
            print('还原验证通过：', json.dumps(actual, ensure_ascii=False))
        finally:
            if not replace and target.startswith('iot_verify_'):
                run(['docker', 'exec', PG, 'dropdb', '-U', 'iot_platform', target], check=False)


def start_console(runtime, api_port, console_port):
    environment = dict(os.environ); environment['IOT_API_PROXY_TARGET'] = f'http://127.0.0.1:{api_port}'
    with (STATE / 'console.log').open('ab') as output:
        process = subprocess.Popen(['pnpm', '--dir', 'platform/frontend', '--filter', '@iot-platform/console', 'preview', '--host', '127.0.0.1',
                                    '--port', str(console_port), '--strictPort', '--outDir', str(runtime / 'console')], cwd=ROOT,
                                   env=environment, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT, start_new_session=True)
    (STATE / 'console.pid').write_text(str(process.pid))
    wait_url(f'http://127.0.0.1:{console_port}/')


def assign_local_gateway():
    # This runner explicitly owns one local gateway. Preserve all existing assignments;
    # only upgrade unassigned driver devices in this Development instance.
    base = f'http://127.0.0.1:{API_PORT}'
    def request(path, value=None):
        data = None if value is None else json.dumps(value).encode()
        req = urllib.request.Request(base + path, data=data, headers={'Content-Type': 'application/json'}, method='GET' if value is None else 'PUT')
        with urllib.request.urlopen(req, timeout=10) as response:
            return json.load(response)
    assigned = 0
    unsupported = 0
    for tenant in request('/api/v1/tenants/'):
        if tenant.get('status', 'Active') != 'Active': continue
        tenant_id = tenant['id']; cursor = None
        while True:
            path = f'/api/v1/devices/?tenantId={tenant_id}&limit=500'
            if cursor: path += '&cursor=' + urllib.parse.quote(cursor, safe='')
            page = request(path)
            for device in page['items']:
                if device.get('parentDeviceId') or device.get('connectionMode') != 'DriverManaged' or device.get('lifecycleStatus') != 'Active': continue
                target = f"/api/v1/devices/{device['id']}/gateway/?tenantId={tenant_id}"
                ownership = request(target)
                if ownership.get('assignment'): continue
                try:
                    request(target, {'gatewayId': PREFIX, 'expectedRevision': 0, 'authorizeGateway': True})
                    assigned += 1
                except urllib.error.HTTPError as error:
                    problem = json.load(error)
                    if error.code == 400 and problem.get('errorCode') == 'gateway.driver_unavailable': unsupported += 1
                    else: raise
            cursor = page.get('nextCursor')
            if not page.get('hasMore') or not cursor: break
    if assigned: print(f'已为{assigned}台原有设备绑定本地采集网关。')
    if unsupported: print(f'{unsupported}台原有设备暂无兼容网关，请在设备页面分配。')


def start():
    doctor()
    for port in (API_PORT, CONSOLE_PORT):
        if port < 1024 or port > 65535:
            raise RuntimeError('本地端口必须在1024到65535之间。')
    ensure_postgres()
    environment = dict(os.environ); environment['VITE_API_BASE_URL'] = ''
    print('构建本地程序，进度记录到', STATE / 'local.log', flush=True)
    run([str(ROOT / 'platform/scripts/dotnet.sh'), 'restore', 'platform/backend/IoTPlatform.sln', '--locked-mode', '--verbosity', 'minimal'], env=environment)
    run([str(ROOT / 'platform/scripts/dotnet.sh'), 'build', 'platform/backend/IoTPlatform.sln', '--no-restore', '--configuration', 'Release', '--verbosity', 'minimal'], env=environment)
    run(['pnpm', '--dir', 'platform/frontend', 'install', '--frozen-lockfile'], env=environment)
    run(['pnpm', '--dir', 'platform/frontend', 'build'], env=environment)
    stamp = time.strftime('%Y%m%dT%H%M%SZ', time.gmtime()) + '-' + secrets.token_hex(2)
    runtime = STATE / 'runtime' / stamp
    shutil.copytree(ROOT / 'platform/backend/src/Hosts/IoTPlatform.WebApi/bin/Release/net10.0', runtime / 'api')
    shutil.copytree(ROOT / 'platform/backend/src/Hosts/IoTPlatform.Migration/bin/Release/net10.0', runtime / 'migration')
    shutil.copytree(ROOT / 'platform/backend/src/Hosts/IoTPlatform.DeviceGateway/bin/Release/net10.0', runtime / 'gateway')
    shutil.copytree(ROOT / 'platform/frontend/apps/console/dist', runtime / 'console')
    config = env_file()
    present = run(['docker', 'exec', PG, 'psql', '-U', 'iot_platform', '-d', DATABASE, '-At', '-c', "SELECT to_regclass('public.tenants') IS NOT NULL"], capture=True)
    if present == 't':
        print('升级前备份：', backup(), flush=True)
    previous = json.loads((STATE / 'instance.json').read_text()) if (STATE / 'instance.json').exists() else None
    old_names = {}
    stop_app()
    for name in (API, GATEWAY):
        if container(name):
            saved_name = name + '-previous-' + secrets.token_hex(4)
            run(['docker', 'rename', name, saved_name]); old_names[name] = saved_name
    try:
        run(['docker', 'run', '--rm', '--network', NETWORK, '--env-file', str(config), '-v', f'{runtime / "migration"}:/migration:ro', RUNTIME_IMAGE, 'dotnet', '/migration/IoTPlatform.Migration.dll'])
        run(['docker', 'run', '-d', '--name', API, '--network', NETWORK, '--label', 'io.wyan.iot.local.state=' + str(STATE),
             '--env-file', str(config), '--user', f'{os.getuid()}:{os.getgid()}', '-p', f'127.0.0.1:{API_PORT}:8080', '--read-only', '--tmpfs', '/tmp:rw,noexec,nosuid,size=64m',
             '-v', f'{runtime / "api"}:/app:ro', '-v', f'{STATE / "keys"}:/keys', '-w', '/app', RUNTIME_IMAGE, 'dotnet', 'IoTPlatform.WebApi.dll'])
        wait_url(f'http://127.0.0.1:{API_PORT}/health/ready')
        gateway_config = STATE / 'gateway.env'
        values = config.read_text() + 'DOTNET_ENVIRONMENT=Development\nGateway__Id=' + PREFIX + '\nDrivers__EnableSimulator=false\nMqtt__Enabled=false\nCommands__Enabled=true\nEdge__Enabled=true\nEdge__StateDirectory=/edge\n'
        descriptor = os.open(gateway_config, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(descriptor, 'w') as output:
            output.write(values)
        run(['docker', 'run', '-d', '--restart', 'unless-stopped', '--name', GATEWAY, '--network', NETWORK,
             '--label', 'io.wyan.iot.local.state=' + str(STATE), '--env-file', str(gateway_config), '--user', f'{os.getuid()}:{os.getgid()}', '--read-only',
             '--tmpfs', '/tmp:rw,noexec,nosuid,size=64m', '-v', f'{runtime / "gateway"}:/app:ro',
             '-v', f'{STATE / "drivers"}:/drivers', '-v', f'{STATE / "edge"}:/edge', '-w', '/app', RUNTIME_IMAGE, 'dotnet', 'IoTPlatform.DeviceGateway.dll'])

        gateway_deadline = time.monotonic() + 30
        while time.monotonic() < gateway_deadline:
            fresh = run(['docker', 'exec', PG, 'psql', '-U', 'iot_platform', '-d', DATABASE, '-At', '-c',
                         "SELECT count(*) FROM gateway_runtime_reports WHERE gateway_id='" + PREFIX + "' AND heartbeat_at > now()-interval '10 seconds'"], capture=True)
            if fresh == '1':
                break
            time.sleep(.5)
        else:
            raise RuntimeError('DeviceGateway未上报心跳，请检查本地日志。')
        assign_local_gateway()
        start_console(runtime, API_PORT, CONSOLE_PORT)
        (STATE / 'instance.json').write_text(json.dumps({'apiPort': API_PORT, 'consolePort': CONSOLE_PORT, 'api': API, 'postgres': PG, 'gateway': GATEWAY, 'runtime': str(runtime)}, indent=2))
        print(f'已就绪：http://127.0.0.1:{CONSOLE_PORT}/ （PostgreSQL持久化，本地开发身份）')
    except (RuntimeError, OSError):
        stop_console()
        for name in (API, GATEWAY):
            if container(name):
                run(['docker', 'logs', name], check=False)
                run(['docker', 'rm', '-f', name])
            if name in old_names:
                run(['docker', 'rename', old_names[name], name]); run(['docker', 'start', name])
        if previous:
            start_console(Path(previous['runtime']), previous['apiPort'], previous['consolePort'])
        raise RuntimeError('新快照未能就绪，已恢复此前程序；数据库与备份保持，详细错误见local.log。')
    for saved_name in old_names.values():
        run(['docker', 'rm', saved_name])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('command', choices=['doctor', 'start', 'stop', 'status', 'backup', 'verify-backup', 'restore'])
    parser.add_argument('file', nargs='?')
    parser.add_argument('--replace', action='store_true', help='明确允许替换此本地实例的数据；会先创建备份')
    args = parser.parse_args()
    if args.command == 'doctor':
        doctor()
        return
    prepare()
    if args.command == 'start': start()
    elif args.command == 'stop':
        stop_app()
        if container(PG): run(['docker', 'stop', PG])
        print('本地实例已停止，数据库卷、密钥和备份保留。')
    elif args.command == 'status':
        for port, name in ((CONSOLE_PORT, 'Console'), (API_PORT, 'API')):
            with socket.socket() as client:
                client.settimeout(.5); print(name, '运行中' if client.connect_ex(('127.0.0.1', port)) == 0 else '未运行', port)
        print('数据目录：', STATE)
    elif args.command == 'backup': print(backup())
    else:
        if not args.file: parser.error('请指定备份文件。')
        if args.command == 'restore' and not args.replace: parser.error('替换本地数据需要显式传入 --replace；只验证还原请使用 verify-backup。')
        verify_or_restore(Path(args.file).resolve(), args.command == 'restore')
        if args.command == 'restore': print('恢复完成；运行 start 重新启动程序。')


if __name__ == '__main__':
    try: main()
    except (RuntimeError, OSError, ValueError, tarfile.TarError) as error:
        print(str(error), file=__import__('sys').stderr)
        raise SystemExit(1)
