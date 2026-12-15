using MainClient.Common;
using System;
using System.Net;

namespace MainClient.Services
{
    internal sealed class NotificationService(RunLog log)
    {
        public void SendSms(string name, string phone)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(phone))
            {
                return;
            }
            try
            {
                HttpHelper http = new HttpHelper();
                var item = new HttpItem()
                {
                    URL = AppSetting.SmsApiUrl,
                    Method = "POST",
                    ContentType = "application/x-www-form-urlencoded",
                    Postdata = $"name={System.Web.HttpUtility.UrlEncode(name)}&phone={phone}",
                    Timeout = 10000,
                    Allowautoredirect = true,
                };
                var hr = http.GetHtml(item);
                if (hr.StatusCode == System.Net.HttpStatusCode.OK)
                {
                    log.Write("[详细] " + hr.Html);
                }
                else log.Write($"短信发送失败，HTTP {(int)hr.StatusCode}");
            }
            catch (Exception ex)
            {
                log.Write("短信发送失败，" + ex.Message);

            }
        }
    }
}
