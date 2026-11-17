using IoTPlatform.BuildingBlocks.Drivers;

namespace IoTPlatform.Adapters.Snmp;

public sealed class SnmpDriverFactory : IPlatformDriverFactory
{
    public DriverManifest Manifest { get; } = new(
        DriverId: "core.snmp",
        Version: "1.0.0",
        PlatformContractRange: "1.x",
        Protocol: "SNMP v2c/v3",
        Vendor: "IoTPlatform",
        Models: ["RFC 1628 UPS-MIB and vendor MIB devices"],
        Capabilities: new HashSet<string>(StringComparer.Ordinal) { DriverCapabilities.Poll },
        TransportTypes: new HashSet<string>(StringComparer.Ordinal) { "udp" },
        TransportConfigSchema: """
            {
              "type":"object",
              "required":["host"],
              "properties":{
                "host":{"type":"string","title":"设备地址","description":"SNMP Agent 的 IP 地址或主机名","minLength":1,"maxLength":253},
                "port":{"type":"integer","title":"UDP 端口","default":161,"minimum":1,"maximum":65535},
                "timeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":2000,"minimum":100,"maximum":60000},
                "retries":{"type":"integer","title":"失败重试次数","default":1,"minimum":0,"maximum":5},
                "maxOidsPerRequest":{"type":"integer","title":"单次读取点位数","default":20,"minimum":1,"maximum":100}
              },
              "additionalProperties":false
            }
            """,
        DeviceConfigSchema: """
            {
              "type":"object",
              "properties":{
                "version":{"title":"SNMP 安全版本","enum":["v3-auth-priv","v3-auth-no-priv","v2c"],"default":"v3-auth-priv"},
                "communityEnvironmentVariable":{"type":"string","title":"团体字环境变量","description":"仅 SNMP v2c 使用；平台只保存变量名，不保存团体字","default":"IOT_SNMP_COMMUNITY","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},
                "username":{"type":"string","title":"SNMP v3 用户名","maxLength":64},
                "authenticationProtocol":{"title":"认证算法","enum":["sha256","sha1"],"default":"sha256"},
                "authenticationPasswordEnvironmentVariable":{"type":"string","title":"认证口令环境变量","description":"仅保存变量名","default":"IOT_SNMP_AUTH_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},
                "privacyProtocol":{"title":"加密算法","enum":["aes128","aes256"],"default":"aes128"},
                "privacyPasswordEnvironmentVariable":{"type":"string","title":"加密口令环境变量","description":"仅保存变量名","default":"IOT_SNMP_PRIV_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"}
              },
              "additionalProperties":false
            }
            """,
        IsolationMode: DriverIsolationMode.InProcess,
        ResourceLimits: new DriverResourceLimits(20_000, 4, 60_000, 1_024),
        EntryPoint: typeof(SnmpDriver).FullName!,
        Checksum: null,
        Signature: null,
        License: "SharpSnmpLib MIT; platform adapter Apache-2.0",
        Support: "SNMP v2c GET 与 RFC 1628 UPS-MIB 已通过协议夹具验证。SNMP v3 已实现 SHA/AES，但仍需与真实 Agent 联调；未记录认证证据前不承诺具体厂商型号。",
        Certification: new DriverCertification(
            DriverCertificationLevels.ProtocolFixture,
            new DateTimeOffset(2026, 10, 17, 0, 0, 0, TimeSpan.Zero),
            "platform/backend/tests/IoTPlatform.Modules.Tests/IdcProtocolDriverTests.cs",
            ["SNMP v2c authenticated UDP GET", "RFC 1628 numeric/string decoding", "credential-redacted diagnostic frames"],
            ["SNMP v3 agent interoperability", "vendor UPS firmware and MIB", "long-running packet-loss recovery"]));

    public IPlatformDeviceDriver Create() => new SnmpDriver(Manifest);
}
