namespace IoTPlatform.WebApi;

internal static class NotificationProviderCatalog
{
    internal static readonly object[] Providers =
    [
        new { id = "Smtp", name = "电子邮件", settingsSchema = """
            {"type":"object","required":["host","port","security","from","recipients"],"properties":{
              "host":{"type":"string","title":"SMTP服务器"},"port":{"type":"integer","title":"端口","default":587,"minimum":1,"maximum":65535},
              "security":{"type":"string","title":"连接加密","enum":["StartTls","SslOnConnect"],"default":"StartTls"},
              "username":{"type":"string","title":"登录账号"},"from":{"type":"string","title":"发件地址"},
              "recipients":{"type":"string","title":"收件地址","description":"多个地址以逗号分隔"}}}
            """, secretsSchema = """
            {"type":"object","properties":{"password":{"type":"string","title":"邮箱密码或授权码","writeOnly":true}}}
            """ },
        new { id = "WeCom", name = "企业微信机器人", settingsSchema = "{}", secretsSchema = """
            {"type":"object","required":["token"],"properties":{"token":{"type":"string","title":"机器人Webhook Key","writeOnly":true}}}
            """ },
        new { id = "DingTalk", name = "钉钉机器人", settingsSchema = "{}", secretsSchema = """
            {"type":"object","required":["token"],"properties":{"token":{"type":"string","title":"Access Token","writeOnly":true},"signingSecret":{"type":"string","title":"加签密钥","writeOnly":true}}}
            """ },
        new { id = "Webhook", name = "Webhook", settingsSchema = """
            {"type":"object","required":["url"],"properties":{"url":{"type":"string","title":"接收地址","format":"uri"}}}
            """, secretsSchema = """
            {"type":"object","properties":{"token":{"type":"string","title":"Bearer Token","writeOnly":true}}}
            """ },
        new { id = "TencentSms", name = "腾讯云短信", settingsSchema = """
            {"type":"object","required":["appId","signName","templateId","region","phoneNumbers"],"properties":{
              "appId":{"type":"string","title":"短信SDK AppID"},"signName":{"type":"string","title":"已审核签名"},
              "templateId":{"type":"string","title":"已审核模板ID"},"region":{"type":"string","title":"地域","enum":["ap-guangzhou","ap-nanjing","ap-beijing"],"default":"ap-guangzhou"},
              "phoneNumbers":{"type":"string","title":"接收号码","description":"使用+国家码格式，多个号码以逗号分隔"},
              "templateParameters":{"type":"string","title":"模板参数","format":"textarea","default":"{{title}}\n{{message}}","description":"每行一个参数，可使用{{title}}和{{message}}"}}}
            """, secretsSchema = """
            {"type":"object","required":["secretId","secretKey"],"properties":{"secretId":{"type":"string","title":"Secret ID","writeOnly":true},"secretKey":{"type":"string","title":"Secret Key","writeOnly":true}}}
            """ }
    ];
}
