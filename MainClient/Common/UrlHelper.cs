using MainClient.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Web;

namespace MainClient.Common
{
    public class UrlHelper
    {

        /// <summary>从未修改的模板生成当前 UV 的网址列表。</summary>
        public static List<string> FormatUrlTexts(IEnumerable<string> templates, string ip, JToken param, OSType os, JToken dev)
        {
            var result = new List<string>();
            foreach (var template in templates)
                result.Add(string.IsNullOrWhiteSpace(template) || template == "_" ? template : FormatUrlText(template, ip, param, os, dev));
            return result;
        }

        /// <summary>
        /// 秒针URL处理
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        public static string FormatUrlText(string url, string ip, JToken param, OSType os, JToken dev)
        {
            string domain = new Uri(url).Host;

            if (domain.Contains("miaozhen.com"))
            {
                url = miaozhen(url, ip, param, os, dev);
            }
            else if (domain.Contains("gridsumdissector.com"))
            {
                url = gridsumdissector(url, ip, param, os, dev);
            }
            else if (domain.Contains("ipinyou.com"))
            {
                url = ipinyou(url, ip, param, os, dev);
            }
            else if (domain.Contains("stats.dmp.ghac.cn"))
            {
                url = dmpghac(url, ip, param, os, dev);
            }
            else if (domain.Contains("mafengwo.cn"))
            {
                url = mafengwo(url, ip, param, os, dev);
            }
            else
            {
                url = other_process_url(url, ip, param, os, dev);
            }
            return url;
        }





        /// <summary>
        /// 秒针URL处理
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        private static string miaozhen(string url, string ip, JToken param, OSType os, JToken dev)
        {
            //__OS__//1位数字,取0~3。0表示Android，1表示iOS，2表示Windows Phone，3表示其他
            if (os == OSType.ANDROID)
            {
                url = url.Replace("__OS__", "0");
            }
            else if (os == OSType.IOS)
            {
                url = url.Replace("__OS__", "1");
            }

            else if (os == OSType.WINDOWS_PHONE)
            {
                url = url.Replace("__OS__", "2");
            }
            else
            {
                url = url.Replace("__OS__", "3");
            }

            if (param["huichuanip"] != null && param["huichuanip"].ToString().Equals("on") && !string.IsNullOrWhiteSpace(ip))
            {
                url = url.Replace("__IP__", ip);
            }

            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {
                url = url.Replace("__UA__", System.Web.HttpUtility.UrlEncode(dev["ua"].ToString()));
                url = url.Replace("__TS__", CommonHelper.UnixTimeNow().ToString());


                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("__IDFA1__", CommonHelper.MD5Hash(idfa))
                            .Replace("__IDFA__", idfa);
                    }
                }

                else if (os == OSType.ANDROID)
                {
                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd51 = CommonHelper.MD5Hash(mac);
                        string macmd52 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("__MAC1__", macmd51)
                                 .Replace("__MAC__", macmd52);
                    }

                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("__ANDROIDID__", CommonHelper.MD5Hash(androidid))
                                 .Replace("__ANDROIDID1__", androidid);
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("__OAID__", oaid)
                                 .Replace("__OAID1__", CommonHelper.MD5Hash(oaid));

                    }

                    string imei = dev?["imei"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(imei))
                    {
                        url = url.Replace("__IMEI__", CommonHelper.MD5Hash(imei));
                    }

                }
            }
            return url;
        }



        /// <summary>
        /// 国双URL
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        private static string gridsumdissector(string url, string ip, JToken param, OSType os, JToken dev)
        {
            //https://i.gridsumdissector.com/v/?gscmd=impress&gid=gad_155_Y9RU7SQW&os=__OS__&if=__IDFA__&oid=__OPENUDID__&aid=__ANDROIDID__&im=__IMEI__&oa=__OAID__&m=__MAC__&ip=__IP__&ts=__TS__&did=__DUID__&aaid=__AAID__&uid=__UDID__&odin=__ODIN__&ua=__UA__&lbs=__LBS__

            if (param["huichuanip"] != null && param["huichuanip"].ToString().Equals("on") && !string.IsNullOrWhiteSpace(ip))
            {
                url = url.Replace("__IP__", ip);
            }
            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {
                if (os == OSType.ANDROID)
                    url = url.Replace("__OS__", "0");
                else if (os == OSType.IOS)
                    url = url.Replace("__OS__", "1");
                else if (os == OSType.WINDOWS_PHONE)
                    url = url.Replace("__OS__", "2");
                else
                    url = url.Replace("__OS__", "3");


                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("__IDFA1__", CommonHelper.MD5Hash(idfa))
                            .Replace("__IDFA__", idfa);
                    }

                }
                else if (os == OSType.ANDROID)
                {
                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("__ANDROIDID__", CommonHelper.MD5Hash(androidid))
                                 .Replace("__ANDROIDID1__", androidid);
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("__OAID__", oaid)
                                 .Replace("__OAID1__", CommonHelper.MD5Hash(oaid));

                    }
                    else
                    {
                        string imei = dev?["imei"]?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(imei))
                        {
                            url = url.Replace("__IMEI__", CommonHelper.MD5Hash(imei));
                        }
                    }
                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd51 = CommonHelper.MD5Hash(mac);
                        string macmd52 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("__MAC1__", macmd51)
                                 .Replace("__MAC__", macmd52);
                    }
                }
                url = url.Replace("__TS__", CommonHelper.UnixTimeNow().ToString());
            }
            return url;
        }

        /// <summary>
        /// 深演广告
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        private static string ipinyou(string url, string ip, JToken param, OSType os, JToken dev)
        {
            //http://vt.ipinyou.com/IinK3066gI5vwOkVZ-.IcX5R_.sWLZhPIi7pbkvccpO3kUXEe5DrZWFlJbrDuAyySZ_T8kzY9epmcXfrEv_RzyW4f.txHx607mbPPtH8cJVys8k_?tmp=[timestamp]&mob_idfa=[idfa]&mob_imei=[imei]&mob_android=[androidid]&mob_os=[os]&mob_oaid=[oaid]&mob_mac=[mac]

            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {

                url = url.Replace("[timestamp]", CommonHelper.UnixTimeNow().ToString());
                if (os == OSType.ANDROID)
                {
                    url = url.Replace("[os]", "0");
                }
                else if (os == OSType.IOS)
                {
                    url = url.Replace("[os]", "1");
                }
                else if (os == OSType.WINDOWS_PHONE)
                {
                    url = url.Replace("[os]", "2");
                }
                else
                {
                    url = url.Replace("[os]", "3");
                }

                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("[idfa]", idfa);
                    }

                }
                else if (os == OSType.ANDROID)
                {

                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("[androidid]", CommonHelper.MD5Hash(androidid));
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("[oaid]", CommonHelper.MD5Hash(oaid));

                    }
                    else
                    {
                        string imei = dev?["imei"]?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(imei))
                        {
                            url = url.Replace("[imei]", CommonHelper.MD5Hash(imei));
                        }
                    }
                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd5 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("[mac]", macmd5);
                    }
                }
            }
            return url;
        }

        /// <summary>
        /// 广本DMP
        ///  https://stats.dmp.ghac.cn/imp/QGe3gXV_J7tzpt.MeAYoP?u=__URL__&os=__OS__&imei=__IMEI__&mac=__MAC__&mac1=__MAC1__&idfa=__IDFA__&oaid=__OAID__&aaid=__AAID__&openudid=__OPENUDID__&androidid=__ANDROIDID__&duid=__DUID__&ip=__IP__&ua=__UA__&ts=__TS__
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        private static string dmpghac(string url, string ip, JToken param, OSType os, JToken dev)
        {
            //__OS__//1位数字,取0~3。0表示Android，1表示iOS，2表示Windows Phone，3表示其他
            if (os == OSType.ANDROID)
            {
                url = url.Replace("__OS__", "0");
            }
            else if (os == OSType.IOS)
            {
                url = url.Replace("__OS__", "1");
            }

            else if (os == OSType.WINDOWS_PHONE)
            {
                url = url.Replace("__OS__", "2");
            }
            else
            {
                url = url.Replace("__OS__", "3");
            }

            if (param["huichuanip"] != null && param["huichuanip"].ToString().Equals("on") && !string.IsNullOrWhiteSpace(ip))
            {
                url = url.Replace("__IP__", ip);
            }

            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {
                url = url.Replace("__UA__", System.Web.HttpUtility.UrlEncode(dev["ua"].ToString()));
                url = url.Replace("__TS__", CommonHelper.UnixTimeNow().ToString());

                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("__IDFA1__", CommonHelper.MD5Hash(idfa))
                            .Replace("__IDFA__", idfa);
                    }
                }
                else if (os == OSType.ANDROID)
                {
                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("__ANDROIDID__", CommonHelper.MD5Hash(androidid))
                                 .Replace("__ANDROIDID1__", androidid);
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("__OAID__", oaid)
                                 .Replace("__OAID1__", CommonHelper.MD5Hash(oaid));

                    }
                    else
                    {
                        string imei = dev?["imei"]?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(imei))
                        {
                            url = url.Replace("__IMEI__", CommonHelper.MD5Hash(imei));
                        }
                    }
                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd51 = CommonHelper.MD5Hash(mac);
                        string macmd52 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("__MAC1__", macmd51)
                                 .Replace("__MAC__", macmd52);
                    }
                }
            }
            return url;
        }




        /// <summary>
        /// 秒针URL处理
        /// </summary>
        /// <param name="url"></param>
        /// <param name="ip"></param>
        /// <param name="param"></param>
        /// <param name="os"></param>
        /// <param name="dev"></param>
        /// <returns></returns>
        private static string mafengwo(string url, string ip, JToken param, OSType os, JToken dev)
        {
            var updates = new Dictionary<string, string>();
            var ts = CommonHelper.UnixTimeNow();

            //__OS__//1位数字,取0~3。0表示Android，1表示iOS，2表示Windows Phone，3表示其他
            if (os == OSType.ANDROID)
            {
                updates.Add("__OS__", "0");
            }
            else if (os == OSType.IOS)
            {
                updates.Add("__OS__", "1");
            }

            else if (os == OSType.WINDOWS_PHONE)
            {
                updates.Add("__OS__", "2");
            }
            else
            {
                updates.Add("__OS__", "3");
            }

            if (param["huichuanip"] != null && param["huichuanip"].ToString().Equals("on") && !string.IsNullOrWhiteSpace(ip))
            {
                updates.Add("__IP__", ip);
            }

            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {
                updates.Add("__UA__", System.Web.HttpUtility.UrlEncode(dev["ua"].ToString()));
                updates.Add("__TS__", CommonHelper.UnixTimeNow().ToString());



                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("__IDFA1__", CommonHelper.MD5Hash(idfa))
                            .Replace("__IDFA__", idfa);
                    }
                }

                else if (os == OSType.ANDROID)
                {
                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("__ANDROIDID__", CommonHelper.MD5Hash(androidid))
                                 .Replace("__ANDROIDID1__", androidid);
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("__OAID__", oaid)
                                 .Replace("__OAID1__", CommonHelper.MD5Hash(oaid));

                    }
                    else
                    {
                        string imei = dev?["imei"]?.ToString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(imei))
                        {
                            url = url.Replace("__IMEI__", CommonHelper.MD5Hash(imei));
                        }
                    }
                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd51 = CommonHelper.MD5Hash(mac);
                        string macmd52 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("__MAC1__", macmd51)
                                 .Replace("__MAC__", macmd52);
                    }
                }

            }
            return url;
        }






        private static string other_process_url(string url, string ip, JToken param, OSType os, JToken dev)
        {
            //__OS__//1位数字,取0~3。0表示Android，1表示iOS，2表示Windows Phone，3表示其他
            if (os == OSType.ANDROID)
            {
                url = url.Replace("__OS__", "0");
            }
            else if (os == OSType.IOS)
            {
                url = url.Replace("__OS__", "1");
            }

            else if (os == OSType.WINDOWS_PHONE)
            {
                url = url.Replace("__OS__", "2");
            }
            else
            {
                url = url.Replace("__OS__", "3");
            }

            if (param["huichuanip"] != null && param["huichuanip"].ToString().Equals("on") && !string.IsNullOrWhiteSpace(ip))
            {
                url = url.Replace("__IP__", ip);
            }


            url = url.Replace("__TS__", CommonHelper.UnixTimeNow().ToString());


            if (param["huichuan"] != null && param["huichuan"].ToString().Equals("on"))
            {
                url = url.Replace("__UA__", System.Web.HttpUtility.UrlEncode(dev["ua"].Value<string>()));
                if (dev["osv"] != null)
                {
                    url = url.Replace("__OSVS__", dev["osv"].Value<string>());
                }


                if (os == OSType.IOS)
                {
                    string idfa = dev?["idfa"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(idfa))
                    {
                        url = url.Replace("__IDFA1__", CommonHelper.MD5Hash(idfa))
                            .Replace("__IDFA__", idfa);
                    }
                }

                else if (os == OSType.ANDROID)
                {
                    string androidid = dev?["androidid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(androidid))
                    {
                        url = url.Replace("__ANDROIDID__", CommonHelper.MD5Hash(androidid))
                                 .Replace("__ANDROIDID1__", androidid);
                    }

                    string oaid = dev?["oaid"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(oaid))
                    {
                        url = url.Replace("__OAID__", oaid)
                                 .Replace("__OAID1__", CommonHelper.MD5Hash(oaid));

                    }

                    string imei = dev?["imei"]?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(imei))
                    {
                        url = url.Replace("__IMEI__", CommonHelper.MD5Hash(imei));
                    }

                    string mac = dev?["mac"]?.ToString()?.Trim().ToUpperInvariant();
                    if (!string.IsNullOrWhiteSpace(mac))
                    {
                        string macmd51 = CommonHelper.MD5Hash(mac);
                        string macmd52 = CommonHelper.MD5Hash(mac.Replace(":", ""));

                        url = url.Replace("__MAC1__", macmd51)
                                 .Replace("__MAC__", macmd52);
                    }
                }
            }
            return url;
        }

    }
}
