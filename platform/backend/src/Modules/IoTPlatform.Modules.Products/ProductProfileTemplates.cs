namespace IoTPlatform.Modules.Products;

public sealed record ProductProfileTemplate(
    string TemplateId,
    string Name,
    string Category,
    string Description,
    string DriverId,
    string DriverVersionRange,
    string TransportConfigSchema,
    string DeviceConfigSchema,
    IReadOnlyList<PointDefinition> Properties,
    IReadOnlyList<FunctionDefinition> Functions,
    IReadOnlyList<EventDefinition> Events,
    string? WidgetHints = null,
    string PlatformContractRange = "1.x");

public static class ProductProfileTemplates
{
    private static readonly IReadOnlyList<ProductProfileTemplate> Templates =
    [
        Template("mqtt-agriculture-sensor", "农业环境与土壤传感器", "农业监测",
            "可编辑的 MQTT 标准物模型；设备或协议网关需按平台消息契约上报。", "mqtt.normalized", "1.x", "{}", "{}", [],
            [
                PointDefinition.Create("air.temperature", "空气温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, samplingMode: SamplingMode.Push),
                PointDefinition.Create("air.humidity", "空气湿度", CapabilityDataType.Decimal, PointAccessMode.Read, "%RH", 1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Push),
                PointDefinition.Create("soil.temperature", "土壤温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, samplingMode: SamplingMode.Push),
                PointDefinition.Create("soil.moisture", "土壤含水率", CapabilityDataType.Decimal, PointAccessMode.Read, "%", 1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Push),
                PointDefinition.Create("soil.ph", "土壤 pH", CapabilityDataType.Decimal, PointAccessMode.Read, precision: 2, minimum: 0, maximum: 14, samplingMode: SamplingMode.Push),
                PointDefinition.Create("light.illuminance", "光照度", CapabilityDataType.Decimal, PointAccessMode.Read, "lx", minimum: 0, samplingMode: SamplingMode.Push),
                PointDefinition.Create("longitude", "WGS84 经度", CapabilityDataType.Decimal, PointAccessMode.Read, "°", 6, minimum: -180, maximum: 180, samplingMode: SamplingMode.Push),
                PointDefinition.Create("latitude", "WGS84 纬度", CapabilityDataType.Decimal, PointAccessMode.Read, "°", 6, minimum: -90, maximum: 90, samplingMode: SamplingMode.Push)
            ], [], []),
        Template("mqtt-community-meter", "社区能耗与漏水监测", "社区设施",
            "可编辑的 MQTT 能耗物模型；按实际设备删除未提供的点位并配置消息映射。", "mqtt.normalized", "1.x", "{}", "{}", [],
            [
                PointDefinition.Create("energy.total", "累计电能", CapabilityDataType.Decimal, PointAccessMode.Read, "kWh", 2, minimum: 0, samplingMode: SamplingMode.Push),
                PointDefinition.Create("water.total", "累计用水", CapabilityDataType.Decimal, PointAccessMode.Read, "m³", 3, minimum: 0, samplingMode: SamplingMode.Push),
                PointDefinition.Create("water.flow", "瞬时流量", CapabilityDataType.Decimal, PointAccessMode.Read, "m³/h", 3, minimum: 0, samplingMode: SamplingMode.Push),
                PointDefinition.Create("water.leak", "漏水状态", CapabilityDataType.Boolean, PointAccessMode.Read, samplingMode: SamplingMode.Push),
                PointDefinition.Create("battery.level", "电池电量", CapabilityDataType.Decimal, PointAccessMode.Read, "%", 1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Push)
            ], [EventDefinition.Create("meter.alarm", "设备报警", """{"type":"object","properties":{"code":{"type":"string"},"message":{"type":"string"}},"required":["code"]}""")], []),
        Template("mqtt-location-tracker", "设备位置与资产跟踪", "定位与移动设备",
            "经纬度必须以 WGS84 在同次报告中上报；地图不会自动推测坐标。", "mqtt.normalized", "1.x", "{}", "{}", [],
            [
                PointDefinition.Create("longitude", "WGS84 经度", CapabilityDataType.Decimal, PointAccessMode.Read, "°", 6, minimum: -180, maximum: 180, samplingMode: SamplingMode.Push),
                PointDefinition.Create("latitude", "WGS84 纬度", CapabilityDataType.Decimal, PointAccessMode.Read, "°", 6, minimum: -90, maximum: 90, samplingMode: SamplingMode.Push),
                PointDefinition.Create("speed", "移动速度", CapabilityDataType.Decimal, PointAccessMode.Read, "km/h", 1, minimum: 0, samplingMode: SamplingMode.Push),
                PointDefinition.Create("battery.level", "电池电量", CapabilityDataType.Decimal, PointAccessMode.Read, "%", 1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Push)
            ], [], []),
        Template(
            "modbus-tcp-access-controller",
            "Modbus TCP 门禁控制器",
            "门禁与安防",
            "轮询门状态与控制线圈，包含远程开门、状态确认和温度采集。",
            "core.modbus-tcp",
            "1.x",
            """{"type":"object","required":["host"],"additionalProperties":false,"properties":{"host":{"type":"string","title":"主机地址","description":"门禁控制器 IP 地址或主机名","minLength":1},"port":{"type":"integer","title":"TCP 端口","minimum":1,"maximum":65535,"default":502},"connectTimeoutMs":{"type":"integer","title":"连接超时（毫秒）","minimum":100,"maximum":60000,"default":5000},"requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","minimum":100,"maximum":60000,"default":3000}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"unitId":{"type":"integer","title":"从站地址 Unit ID","minimum":0,"maximum":255,"default":1},"byteOrder":{"title":"字节序","enum":["BigEndian","LittleEndian"],"default":"BigEndian"},"wordOrder":{"title":"字序","enum":["BigEndian","LittleEndian"],"default":"BigEndian"},"functionMappings":{"type":"object","title":"功能映射（高级）","description":"模板已配置远程开门属性，一般无需修改"}}}""",
            [PointDefinition.Create("door.output", "开门输出", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "coil:0:boolean")],
            [PointDefinition.Create("controller.temperature", "控制器温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", precision: 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:1:int16")],
            [EventDefinition.Create("door.forced_open", "门被强行打开", """{"type":"object","additionalProperties":false,"properties":{"door":{"type":"string"},"occurredAt":{"type":"string"}},"required":["door"]}""")],
            [FunctionDefinition.Create("door.open", "远程开门", "{}", CommandRiskLevel.High, "device", 5_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "door.output == true")]),
        Template(
            "modbus-tcp-environment-controller",
            "Modbus TCP 通用环境控制器",
            "通用设备",
            "通过一个 Modbus TCP 端点和独立 Unit ID 采集环境、电力、告警与运行状态，并支持启停和温度设定值回读；可直接用于百设备联调，真实项目应复制为具体厂商型号并按寄存器表认证。",
            "core.modbus-tcp",
            "1.x",
            """{"type":"object","required":["host"],"additionalProperties":false,"properties":{"host":{"type":"string","title":"设备或网关地址","description":"Modbus TCP Server 的 IP 地址或可解析主机名","minLength":1,"maxLength":253},"port":{"type":"integer","title":"TCP 端口","default":1502,"minimum":1,"maximum":65535},"connectTimeoutMs":{"type":"integer","title":"连接超时（毫秒）","default":5000,"minimum":100,"maximum":60000},"requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":3000,"minimum":100,"maximum":60000}}}""",
            """{"type":"object","additionalProperties":false,"properties":{"unitId":{"type":"integer","title":"设备地址 Unit ID","default":1,"minimum":1,"maximum":247},"byteOrder":{"title":"字节序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},"wordOrder":{"title":"字序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},"functionMappings":{"type":"object","title":"功能映射","description":"模板已提供启停与温度设定功能映射，批量接入时自动生成","default":{"equipment.run.set":{"pointId":"equipment.running","valueParameter":"value"},"control.temperature_setpoint.set":{"pointId":"control.temperature_setpoint","valueParameter":"value"}}}}}""",
            [],
            [
                PointDefinition.Create("equipment.running", "运行状态", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "coil:0:boolean"),
                PointDefinition.Create("environment.temperature", "环境温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:0:int16"),
                PointDefinition.Create("environment.humidity", "环境湿度", CapabilityDataType.Decimal, PointAccessMode.Read, "%RH", 1, scale: 0.1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:1:uint16"),
                PointDefinition.Create("power.voltage", "工作电压", CapabilityDataType.Decimal, PointAccessMode.Read, "V", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:2:uint16"),
                PointDefinition.Create("power.current", "工作电流", CapabilityDataType.Decimal, PointAccessMode.Read, "A", 2, scale: 0.01, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:3:uint16"),
                PointDefinition.Create("power.active_kw", "有功功率", CapabilityDataType.Decimal, PointAccessMode.Read, "kW", 2, scale: 0.01, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:4:uint16"),
                PointDefinition.Create("power.energy_kwh", "累计电量", CapabilityDataType.Decimal, PointAccessMode.Read, "kWh", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:5:uint32"),
                PointDefinition.Create("operation.alarm_code", "告警码", CapabilityDataType.Enumeration, PointAccessMode.Read, enumMap: new Dictionary<string, string> { ["0"] = "正常", ["1"] = "温度过高", ["2"] = "周期维护" }, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:7:uint16"),
                PointDefinition.Create("operation.heartbeat", "心跳计数", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:8:uint16"),
                PointDefinition.Create("control.temperature_setpoint", "温度设定值", CapabilityDataType.Integer, PointAccessMode.ReadWrite, "℃", minimum: 15, maximum: 35, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:10:int16"),
                PointDefinition.Create("device.unit_id", "设备地址", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 10_000, address: "holding:20:uint16"),
                PointDefinition.Create("operation.alarm_active", "告警状态", CapabilityDataType.Boolean, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "discrete:0:boolean")
            ],
            [],
            [
                FunctionDefinition.Create("equipment.run.set", "设置运行状态", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"boolean","title":"运行状态","description":"开启或停止设备运行"}},"required":["value"]}""", CommandRiskLevel.High, "device", 5_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "equipment.running == parameters.value"),
                FunctionDefinition.Create("control.temperature_setpoint.set", "设置目标温度", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"integer","title":"目标温度","description":"允许范围 15 至 35 ℃","minimum":15,"maximum":35}},"required":["value"]}""", CommandRiskLevel.Medium, "device", 5_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "control.temperature_setpoint == parameters.value")
            ],
            """{"preferredWidgets":["status","gauge","trend","command"],"primaryPoints":["equipment.running","environment.temperature","environment.humidity","power.active_kw","operation.alarm_active"]}"""),
        Template(
            "mqtt-environment-sensor",
            "MQTT 温湿度传感器",
            "环境监测",
            "设备使用平台认证主动上报温湿度、烟雾和离线状态。",
            "mqtt.normalized",
            "1.x",
            """{"type":"object","additionalProperties":false,"properties":{"topicPrefix":{"type":"string","title":"Topic 前缀","description":"设备发布遥测与事件所用的主题前缀","default":"iot/v1"}}}""",
            "{}",
            [],
            [
                PointDefinition.Create("temperature", "温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, minimum: -50, maximum: 150, samplingMode: SamplingMode.Push),
                PointDefinition.Create("humidity", "湿度", CapabilityDataType.Decimal, PointAccessMode.Read, "%RH", 1, minimum: 0, maximum: 100, samplingMode: SamplingMode.Push),
                PointDefinition.Create("smoke", "烟雾状态", CapabilityDataType.Boolean, PointAccessMode.Read, samplingMode: SamplingMode.Push)
            ],
            [EventDefinition.Create("sensor.alarm", "传感器报警", """{"type":"object","additionalProperties":false,"properties":{"level":{"type":"string","enum":["warning","critical"]},"message":{"type":"string"}},"required":["level"]}""")],
            []),
        Template(
            "mqtt-alarm-panel",
            "MQTT 报警主机",
            "消防与报警",
            "报警主机作为网关，子设备表示防区或 IO 点，主动上报分区状态和报警事件。",
            "mqtt.normalized",
            "1.x",
            """{"type":"object","additionalProperties":false,"properties":{"topicPrefix":{"type":"string","title":"Topic 前缀","description":"报警主机发布事件所用的主题前缀","default":"iot/v1"}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"panelAddress":{"type":"string","title":"主机地址/编号"},"zoneCount":{"type":"integer","title":"防区数量","minimum":1,"maximum":4096}}}""",
            [PointDefinition.Create("panel.armed", "布防状态", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Push)],
            [PointDefinition.Create("panel.online_zones", "在线防区数", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Push)],
            [
                EventDefinition.Create("zone.alarm", "防区报警", """{"type":"object","additionalProperties":false,"properties":{"zoneId":{"type":"string"},"alarmType":{"type":"string"},"active":{"type":"boolean"}},"required":["zoneId","alarmType","active"]}"""),
                EventDefinition.Create("zone.trouble", "防区故障", """{"type":"object","additionalProperties":false,"properties":{"zoneId":{"type":"string"},"code":{"type":"string"}},"required":["zoneId","code"]}""")
            ],
            [
                FunctionDefinition.Create("panel.arm", "主机布防", "{}", CommandRiskLevel.High, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "panel.armed == true"),
                FunctionDefinition.Create("panel.disarm", "主机撤防", "{}", CommandRiskLevel.Critical, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "panel.armed == false")
            ]),
        Template(
            "modbus-rtu-ups-controller",
            "Modbus RTU UPS 与配电控制器",
            "动力与配电",
            "通过 RS-485 轮询输入电压、负载率和告警码，并控制可写继电器；点位地址可覆盖从站号。",
            "core.modbus-rtu",
            "1.x",
            """{"type":"object","required":["portName"],"additionalProperties":false,"properties":{"portName":{"type":"string","title":"串口设备","description":"例如 /dev/ttyUSB0 或 COM3","minLength":1},"baudRate":{"type":"integer","title":"波特率","minimum":300,"maximum":4000000,"default":9600},"dataBits":{"type":"integer","title":"数据位","minimum":5,"maximum":8,"default":8},"parity":{"title":"校验位","enum":["None","Odd","Even","Mark","Space"],"default":"Even"},"stopBits":{"title":"停止位","enum":["One","OnePointFive","Two"],"default":"One"},"requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","minimum":100,"maximum":60000,"default":3000},"retries":{"type":"integer","title":"失败重试次数","minimum":0,"maximum":10,"default":2}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"unitId":{"type":"integer","title":"从站地址 Unit ID","minimum":1,"maximum":247,"default":1},"byteOrder":{"title":"字节序","enum":["BigEndian","LittleEndian"],"default":"BigEndian"},"wordOrder":{"title":"字序","enum":["BigEndian","LittleEndian"],"default":"BigEndian"},"functionMappings":{"type":"object","title":"功能映射（高级）","description":"模板已配置 UPS 继电器功能，一般无需修改"}}}""",
            [PointDefinition.Create("ups.relay", "UPS 继电器输出", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "coil:0:boolean")],
            [
                PointDefinition.Create("ups.input_voltage", "输入电压", CapabilityDataType.Decimal, PointAccessMode.Read, "V", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:0:uint16"),
                PointDefinition.Create("ups.load_percent", "负载率", CapabilityDataType.Decimal, PointAccessMode.Read, "%", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:1:uint16"),
                PointDefinition.Create("ups.alarm_code", "告警码", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "input:2:uint16")
            ],
            [],
            [FunctionDefinition.Create("ups.relay.set", "设置 UPS 继电器", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"boolean"}},"required":["value"]}""", CommandRiskLevel.Critical, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "ups.relay == parameters.value")]),
        Template(
            "opc-ua-machine-controller",
            "OPC UA 设备控制器",
            "工业设备",
            "使用安全会话读取节点状态与工艺值，并对允许写入的节点执行控制。节点标识和类型由 Profile 配置。",
            "core.opc-ua",
            "1.x",
            """{"type":"object","required":["endpointUrl","pkiRoot"],"additionalProperties":false,"properties":{"endpointUrl":{"type":"string","title":"服务端点","description":"例如 opc.tcp://10.0.0.8:4840","minLength":1},"pkiRoot":{"type":"string","title":"PKI 目录","description":"Gateway 容器内的证书信任目录","minLength":1},"useSecurity":{"type":"boolean","title":"启用安全会话","default":true},"autoAcceptUntrustedCertificates":{"type":"boolean","title":"自动接受未受信证书","description":"生产环境应保持关闭","default":false},"sessionTimeoutMs":{"type":"integer","title":"会话超时（毫秒）","minimum":1000,"maximum":3600000,"default":60000}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"username":{"type":"string","title":"用户名","description":"留空时使用匿名认证"},"passwordEnvironmentVariable":{"type":"string","title":"密码环境变量名","description":"只保存环境变量名，不保存密码"},"functionMappings":{"type":"object","title":"功能映射（高级）","description":"模板已配置设备运行功能，一般无需修改"}}}""",
            [PointDefinition.Create("machine.run", "设备运行使能", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "ns=2;s=Machine/Run|boolean")],
            [
                PointDefinition.Create("machine.temperature", "设备温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "ns=2;s=Machine/Temperature|float32"),
                PointDefinition.Create("machine.status", "设备状态码", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "ns=2;s=Machine/Status|int32")
            ],
            [],
            [FunctionDefinition.Create("machine.run.set", "设置运行状态", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"boolean","title":"运行状态","description":"开启或停止设备运行"}},"required":["value"]}""", CommandRiskLevel.High, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "machine.run == parameters.value")]),
        Template(
            "bacnet-hvac-controller",
            "BACnet/IP 暖通控制器",
            "楼宇自控",
            "发现 BACnet/IP 设备，读取房间温度和运行状态，并按 BACnet 写优先级设置温度设定值。",
            "core.bacnet-ip",
            "1.x",
            """{"type":"object","additionalProperties":false,"properties":{"localPort":{"type":"integer","title":"本地 UDP 端口","minimum":1,"maximum":65535,"default":47808},"localAddress":{"type":"string","title":"本地绑定地址","description":"留空时由系统选择网卡"},"timeoutMs":{"type":"integer","title":"请求超时（毫秒）","minimum":100,"maximum":60000,"default":2000},"retries":{"type":"integer","title":"失败重试次数","minimum":1,"maximum":10,"default":3},"discoveryWindowMs":{"type":"integer","title":"发现窗口（毫秒）","minimum":100,"maximum":30000,"default":2000}}}""",
            """{"type":"object","required":["address"],"additionalProperties":true,"properties":{"address":{"type":"string","title":"设备地址","description":"BACnet/IP 目标地址","minLength":1},"deviceId":{"type":"integer","title":"BACnet Device ID","minimum":0,"maximum":4194303},"writePriority":{"type":"integer","title":"写优先级","minimum":1,"maximum":16,"default":8},"functionMappings":{"type":"object","title":"功能映射（高级）","description":"模板已配置温度设定功能，一般无需修改"}}}""",
            [PointDefinition.Create("hvac.setpoint", "温度设定值", CapabilityDataType.Decimal, PointAccessMode.ReadWrite, "℃", 1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "analog-value:1:present-value:real")],
            [
                PointDefinition.Create("hvac.room_temperature", "房间温度", CapabilityDataType.Decimal, PointAccessMode.Read, "℃", 1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "analog-input:0:present-value:real"),
                PointDefinition.Create("hvac.fan_running", "风机运行", CapabilityDataType.Boolean, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "binary-input:0:present-value:boolean")
            ],
            [],
            [FunctionDefinition.Create("hvac.setpoint.set", "设置温度", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"number","minimum":5,"maximum":40}},"required":["value"]}""", CommandRiskLevel.Medium, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "hvac.setpoint == parameters.value")]),
        Template(
            "s7-plc-machine",
            "Siemens S7 PLC 设备",
            "工业设备",
            "连接 S7-200/300/400/1200/1500 或 LOGO!，读取 DB/M/I/Q 区点位并执行写入控制。",
            "core.s7",
            "1.x",
            """{"type":"object","required":["host","cpuType"],"additionalProperties":false,"properties":{"host":{"type":"string","title":"PLC 地址","description":"PLC 的 IP 地址或主机名","minLength":1},"cpuType":{"title":"CPU 系列","enum":["S7200","S7300","S7400","S71200","S71500","Logo0BA8"]},"rack":{"type":"integer","title":"Rack","minimum":0,"maximum":7,"default":0},"slot":{"type":"integer","title":"Slot","description":"S7-300/400 未填写时默认 2，其他系列默认 0","minimum":0,"maximum":31},"readTimeoutMs":{"type":"integer","title":"读取超时（毫秒）","minimum":100,"maximum":60000,"default":5000},"writeTimeoutMs":{"type":"integer","title":"写入超时（毫秒）","minimum":100,"maximum":60000,"default":5000}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"functionMappings":{"type":"object","title":"功能映射（高级）","description":"模板已配置电机控制功能，一般无需修改"}}}""",
            [PointDefinition.Create("plc.motor_start", "电机启动", CapabilityDataType.Boolean, PointAccessMode.ReadWrite, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "DB1.DBX0.0:boolean")],
            [
                PointDefinition.Create("plc.speed", "电机转速", CapabilityDataType.Decimal, PointAccessMode.Read, "rpm", 1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "DB1.DBD4:float32"),
                PointDefinition.Create("plc.fault_code", "故障码", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 1_000, address: "DB1.DBW8:uint16")
            ],
            [],
            [FunctionDefinition.Create("plc.motor.set", "设置电机运行", """{"type":"object","additionalProperties":false,"properties":{"value":{"type":"boolean"}},"required":["value"]}""", CommandRiskLevel.Critical, "device", 10_000, OfflineCommandPolicy.Reject, true, true, CommandSuccessCriterion.StateConfirmed, "plc.motor_start == parameters.value")]),
        Template(
            "snmp-rfc1628-ups",
            "SNMP 标准 UPS（RFC 1628）",
            "动力与配电",
            "按 UPS-MIB 标准 OID 读取型号、电池、输出与告警状态。模板已经过本地 SNMP v2c 协议模拟验证，具体品牌与固件仍需现场认证。",
            "core.snmp",
            "1.x",
            """{"type":"object","required":["host"],"additionalProperties":false,"properties":{"host":{"type":"string","title":"UPS 地址","description":"SNMP Agent 的 IP 地址或主机名","minLength":1,"maxLength":253},"port":{"type":"integer","title":"UDP 端口","default":161,"minimum":1,"maximum":65535},"timeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":2000,"minimum":100,"maximum":60000},"retries":{"type":"integer","title":"失败重试次数","default":1,"minimum":0,"maximum":5},"maxOidsPerRequest":{"type":"integer","title":"单次读取点位数","default":20,"minimum":1,"maximum":100}}}""",
            """{"type":"object","additionalProperties":false,"properties":{"version":{"title":"SNMP 安全版本","enum":["v3-auth-priv","v3-auth-no-priv","v2c"],"default":"v3-auth-priv"},"communityEnvironmentVariable":{"type":"string","title":"团体字环境变量","description":"仅 v2c 使用；只保存变量名","default":"IOT_SNMP_COMMUNITY","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},"username":{"type":"string","title":"SNMP v3 用户名","maxLength":64},"authenticationProtocol":{"title":"认证算法","enum":["sha256","sha1"],"default":"sha256"},"authenticationPasswordEnvironmentVariable":{"type":"string","title":"认证口令环境变量","default":"IOT_SNMP_AUTH_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},"privacyProtocol":{"title":"加密算法","enum":["aes128","aes256"],"default":"aes128"},"privacyPasswordEnvironmentVariable":{"type":"string","title":"加密口令环境变量","default":"IOT_SNMP_PRIV_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"}}}""",
            [PointDefinition.Create("ups.model", "UPS 型号", CapabilityDataType.String, PointAccessMode.Read, address: ".1.3.6.1.2.1.33.1.1.2.0")],
            [
                PointDefinition.Create("ups.battery_status", "电池状态", CapabilityDataType.Enumeration, PointAccessMode.Read, enumMap: new Dictionary<string, string> { ["1"] = "未知", ["2"] = "正常", ["3"] = "电量低", ["4"] = "电量耗尽" }, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: ".1.3.6.1.2.1.33.1.2.1.0"),
                PointDefinition.Create("ups.remaining_minutes", "预计剩余时间", CapabilityDataType.Integer, PointAccessMode.Read, "min", samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 10_000, address: ".1.3.6.1.2.1.33.1.2.3.0"),
                PointDefinition.Create("ups.charge_percent", "电池电量", CapabilityDataType.Integer, PointAccessMode.Read, "%", samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: ".1.3.6.1.2.1.33.1.2.4.0"),
                PointDefinition.Create("ups.battery_temperature", "电池温度", CapabilityDataType.Integer, PointAccessMode.Read, "℃", samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 10_000, address: ".1.3.6.1.2.1.33.1.2.7.0"),
                PointDefinition.Create("ups.output_source", "输出电源来源", CapabilityDataType.Enumeration, PointAccessMode.Read, enumMap: new Dictionary<string, string> { ["1"] = "其他", ["2"] = "无输出", ["3"] = "市电", ["4"] = "旁路", ["5"] = "电池", ["6"] = "升压", ["7"] = "降压" }, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: ".1.3.6.1.2.1.33.1.4.1.0"),
                PointDefinition.Create("ups.output_frequency", "输出频率", CapabilityDataType.Decimal, PointAccessMode.Read, "Hz", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: ".1.3.6.1.2.1.33.1.4.2.0"),
                PointDefinition.Create("ups.output_load_l1", "L1 输出负载率", CapabilityDataType.Integer, PointAccessMode.Read, "%", samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: ".1.3.6.1.2.1.33.1.4.4.1.5.1"),
                PointDefinition.Create("ups.alarms_present", "当前告警数量", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: ".1.3.6.1.2.1.33.1.6.1.0")
            ],
            [],
            []),
        Template(
            "redfish-server-bmc",
            "Redfish 服务器 BMC",
            "服务器与计算",
            "自动发现首个 Redfish ComputerSystem，读取健康、电源、型号、处理器和内存信息。模板已经过本地协议模拟验证，具体 BMC 厂商与固件仍需现场认证。",
            "core.redfish",
            "1.x",
            """{"type":"object","required":["baseUrl"],"additionalProperties":false,"properties":{"baseUrl":{"type":"string","title":"BMC 服务地址","description":"例如 https://10.0.0.21；生产必须使用 HTTPS","minLength":8,"maxLength":2048},"timeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":5000,"minimum":500,"maximum":60000},"maxResponseBytes":{"type":"integer","title":"单资源响应上限","default":1048576,"minimum":1024,"maximum":8388608}}}""",
            """{"type":"object","required":["username"],"additionalProperties":false,"properties":{"username":{"type":"string","title":"BMC 用户名","minLength":1,"maxLength":256},"passwordEnvironmentVariable":{"type":"string","title":"密码环境变量名","description":"只保存变量名，不保存 BMC 密码","default":"IOT_REDFISH_PASSWORD","pattern":"^[A-Z][A-Z0-9_]{1,127}$"},"resourceOverrides":{"type":"object","title":"资源路径覆盖（高级）","description":"只有多系统 BMC 才需覆盖 system、chassis 或 manager"}}}""",
            [PointDefinition.Create("server.model", "服务器型号", CapabilityDataType.String, PointAccessMode.Read, address: "$system#/Model")],
            [
                PointDefinition.Create("server.health", "服务器健康状态", CapabilityDataType.String, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 10_000, address: "$system#/Status/Health"),
                PointDefinition.Create("server.power_state", "电源状态", CapabilityDataType.String, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "$system#/PowerState"),
                PointDefinition.Create("server.processor_count", "处理器数量", CapabilityDataType.Integer, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 60_000, address: "$system#/ProcessorSummary/Count"),
                PointDefinition.Create("server.memory_gib", "系统内存", CapabilityDataType.Decimal, PointAccessMode.Read, "GiB", 1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 60_000, address: "$system#/MemorySummary/TotalSystemMemoryGiB")
            ],
            [],
            []),
        Template(
            "modbus-tcp-power-meter",
            "Modbus TCP 配电监测仪",
            "动力与配电",
            "读取三相配电设备的电压、电流、功率、电能和断路器状态。地址是协议夹具映射，交付时必须按厂商寄存器表复制为具体型号版本。",
            "core.modbus-tcp",
            "1.x",
            """{"type":"object","required":["host"],"additionalProperties":false,"properties":{"host":{"type":"string","title":"配电设备地址","description":"设备 IP 地址或可解析主机名","minLength":1,"maxLength":253},"port":{"type":"integer","title":"TCP 端口","default":502,"minimum":1,"maximum":65535},"connectTimeoutMs":{"type":"integer","title":"连接超时（毫秒）","default":5000,"minimum":100,"maximum":60000},"requestTimeoutMs":{"type":"integer","title":"请求超时（毫秒）","default":3000,"minimum":100,"maximum":60000}}}""",
            """{"type":"object","additionalProperties":true,"properties":{"unitId":{"type":"integer","title":"从站地址 Unit ID","default":1,"minimum":0,"maximum":255},"byteOrder":{"title":"字节序","default":"BigEndian","enum":["BigEndian","LittleEndian"]},"wordOrder":{"title":"字序","default":"BigEndian","enum":["BigEndian","LittleEndian"]}}}""",
            [],
            [
                PointDefinition.Create("power.line_voltage_l1", "L1 线电压", CapabilityDataType.Decimal, PointAccessMode.Read, "V", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:100:uint16"),
                PointDefinition.Create("power.current_l1", "L1 电流", CapabilityDataType.Decimal, PointAccessMode.Read, "A", 2, scale: 0.01, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:101:uint16"),
                PointDefinition.Create("power.active_kw", "有功功率", CapabilityDataType.Decimal, PointAccessMode.Read, "kW", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 5_000, address: "holding:102:int32"),
                PointDefinition.Create("power.energy_kwh", "累计电能", CapabilityDataType.Decimal, PointAccessMode.Read, "kWh", 1, scale: 0.1, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 60_000, address: "holding:104:uint32"),
                PointDefinition.Create("power.breaker_closed", "断路器合闸", CapabilityDataType.Boolean, PointAccessMode.Read, samplingMode: SamplingMode.Poll, samplingIntervalMilliseconds: 2_000, address: "holding:106:boolean")
            ],
            [],
            [])
    ];

    private static ProductProfileTemplate Template(
        string templateId,
        string name,
        string category,
        string description,
        string driverId,
        string driverVersionRange,
        string transportConfigSchema,
        string deviceConfigSchema,
        IReadOnlyList<PointDefinition> configuredProperties,
        IReadOnlyList<PointDefinition> sampledProperties,
        IReadOnlyList<EventDefinition> events,
        IReadOnlyList<FunctionDefinition> functions,
        string? widgetHints = null,
        string platformContractRange = "1.x") =>
        new(
            templateId,
            name,
            category,
            description,
            driverId,
            driverVersionRange,
            transportConfigSchema,
            deviceConfigSchema,
            [.. configuredProperties, .. sampledProperties],
            functions,
            events,
            widgetHints,
            platformContractRange);

    public static IReadOnlyList<ProductProfileTemplate> List() => Templates;

    public static ProductProfileTemplate GetRequired(string templateId) =>
        Templates.FirstOrDefault(item => string.Equals(item.TemplateId, templateId, StringComparison.Ordinal))
        ?? throw new BuildingBlocks.Domain.DomainRuleException("product.template_not_found", "内置产品模板不存在。");
}
