#!/usr/bin/env python3
"""Pack published driver files and sign their exact identity and ZIP digest using a private RSA key."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import zipfile

parser = argparse.ArgumentParser()
parser.add_argument('--directory', type=Path, required=True)
parser.add_argument('--entry', required=True)
parser.add_argument('--driver-id', required=True)
parser.add_argument('--version', required=True)
parser.add_argument('--key-id', required=True)
parser.add_argument('--private-key', type=Path, required=True)
parser.add_argument('--output', type=Path, required=True)
args = parser.parse_args()
directory = args.directory.resolve()
if Path(args.entry).name != args.entry or not (directory / args.entry).is_file():
    raise SystemExit('入口必须是发布目录根部的DLL。')
if args.output.exists():
    raise SystemExit('输出文件已存在，请选择新路径。')
with tempfile.TemporaryDirectory() as temporary:
    bundle = Path(temporary) / 'driver.zip'
    with zipfile.ZipFile(bundle, 'w', zipfile.ZIP_DEFLATED) as archive:
        for item in sorted(directory.rglob('*')):
            if item.is_symlink():
                raise SystemExit('驱动目录不能包含符号链接。')
            if item.is_file() and item.suffix.lower() in {'.dll', '.json', '.so', '.dylib', '.pdb', '.txt'}:
                archive.write(item, item.relative_to(directory).as_posix())
    content = bundle.read_bytes()
    if len(content) > 16 * 1024 * 1024:
        raise SystemExit('压缩后驱动包不能超过16MB。')
    manifest = dict(format='iot.driver-package.v1', driverId=args.driver_id, version=args.version,
                    entryAssembly=args.entry, sha256=hashlib.sha256(content).hexdigest(), sizeBytes=len(content), keyId=args.key_id)
    payload = Path(temporary) / 'payload'; payload.write_bytes(json.dumps(manifest, ensure_ascii=True, separators=(',', ':')).encode())
    signature = Path(temporary) / 'signature'
    subprocess.run(['openssl', 'dgst', '-sha256', '-sign', str(args.private_key), '-sigopt', 'rsa_padding_mode:pss',
                    '-sigopt', 'rsa_pss_saltlen:digest', '-out', str(signature), str(payload)], check=True)
    manifest['signature'] = base64.b64encode(signature.read_bytes()).decode()
    descriptor = os.open(args.output, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    with os.fdopen(descriptor, 'w') as output:
        json.dump(dict(manifest=manifest, base64=base64.b64encode(content).decode()), output, ensure_ascii=False, separators=(',', ':'))
print('已生成签名驱动包：', args.output)
