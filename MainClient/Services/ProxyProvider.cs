using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MainClient.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MainClient.Services
{
    internal sealed class ProxyProvider(AppSetting setting, RunLog log)
    {
        private static readonly Serilog.ILogger logger = Serilog.Log.ForContext<ProxyProvider>();
        private static readonly HttpClient _client = new HttpClient();
        private static JArray region_ipzan = (JArray)JsonConvert.DeserializeObject(Properties.Resources.region_ipzan);
        private static JArray region_51daili = (JArray)JsonConvert.DeserializeObject(Properties.Resources.region_51daili);
        private static JArray region_shenlong = (JArray)JsonConvert.DeserializeObject(Properties.Resources.region_shenlong);
        private static JArray region_xingyuip = (JArray)JsonConvert.DeserializeObject(Properties.Resources.region_xingyuip);

        private static readonly SemaphoreSlim _mutex = new SemaphoreSlim(1);
        public async Task<string> GetIPs(JObject job, int count = 1, CancellationToken token = default)
        {
            string p = string.Empty;
            string c = string.Empty;
            var url = setting.AllIpApiUrl;

            if (url.Contains("service.ipzan.com"))
            {
                #region service.ipzan.com

                if (setting.RealIp)
                {
                    if (Regex.IsMatch(url, @"format=\w+"))
                        url = Regex.Replace(url, @"format=\w+", $"format=json");
                    else
                        url = url += $"&format=json";

                    if (Regex.IsMatch(url, @"realIp=\d+"))
                        url = Regex.Replace(url, @"realIp=\d+", $"realIp=1");
                    else
                        url = url += $"&realIp=1";
                }
                else
                {
                    if (Regex.IsMatch(url, @"format=\w+"))
                        url = Regex.Replace(url, @"format=\w+", $"format=txt");
                }

                if (count > 1)
                {
                    if (Regex.IsMatch(url, @"num=[\d]*"))
                        url = Regex.Replace(url, @"num=[\d]*", $"num={count}");
                    else
                        url = url += $"&num={count}";
                }

                if (job["address"] != null &&
                    !string.IsNullOrEmpty(job["address"].ToString()) &&
                    !job["address"].ToString().Equals("全部"))
                {
                    var addrs = job["address"].ToString().Split(new string[] { "," }, StringSplitOptions.RemoveEmptyEntries);
                    var address = addrs[Math.Abs(Guid.NewGuid().GetHashCode()) % addrs.Length].Split(':');
                    var area_addr = string.Empty;
                    string area = string.Empty;
                    if (address.Length > 1)
                    {
                        var m1 = Regex.Match(address[1], @"\w+");
                        if (m1.Success)
                        {
                            var area_res = region_ipzan.Where(w => w["name"].ToString().Contains(m1.Value)).OrderByDescending(o => Convert.ToInt64(o["code"].ToString())).FirstOrDefault();
                            if (area_res == null)
                            {
                                m1 = Regex.Match(address[0], @"\w+");
                                if (m1.Success)
                                {
                                    area_res = region_ipzan.Where(w => w["name"].ToString().Contains(m1.Value)).OrderByDescending(o => Convert.ToInt64(o["code"].ToString())).FirstOrDefault();
                                }
                            }
                            if (area_res != null)
                            {
                                if (Regex.IsMatch(url, @"area=[\w]*[^&]?"))
                                    url = Regex.Replace(url, @"area=[\w]*[^&]?", $"area={area_res["code"]}");
                                else
                                    url = url += $"&area={area_res["code"]}";
                            }
                        }
                    }
                    else
                    {
                        var m1 = Regex.Match(address[0], @"\w+");
                        if (m1.Success)
                        {
                            var area_res = region_ipzan.Where(w => w["name"].ToString().Contains(m1.Value)).OrderByDescending(o => Convert.ToInt64(o["code"].ToString())).FirstOrDefault();
                            if (area_res != null)
                            {
                                if (Regex.IsMatch(url, @"area=[\w]*[^&]?"))
                                    url = Regex.Replace(url, @"area=[\w]*[^&]?", $"area={area_res["code"]}");
                                else
                                    url = url += $"&area={area_res["code"]}";
                            }
                        }
                    }
                }

                #endregion

            }
            else if (url.Contains("shenlongip.com"))
            {
                #region shenlongip.com

                if (setting.RealIp)
                {
                    if (Regex.IsMatch(url, @"pattern=\w+"))
                        url = Regex.Replace(url, @"pattern=\w+", $"pattern=json");
                    else
                        url = url += $"&pattern=json";

                    if (Regex.IsMatch(url, @"rip=\d+"))
                        url = Regex.Replace(url, @"rip=\d+", $"rip=1");
                    else
                        url = url += $"&rip=1";
                }

                if (count > 1)
                {
                    if (Regex.IsMatch(url, @"count=[\d]*"))
                        url = Regex.Replace(url, @"count=[\d]*", $"count={count}");
                    else
                        url = url += $"&count={count}";
                }

                if (job["address"] != null && !string.IsNullOrEmpty(job["address"].ToString()) && !job["address"].ToString().Equals("全部"))
                {
                    var address_list = job["address"].ToString().Split(new string[] { "," }, StringSplitOptions.RemoveEmptyEntries);
                    List<string> area_codes = new List<string>();
                    foreach (var address in address_list)
                    {
                        if (address.Contains(":"))
                        {
                            var address_values = address.Split(':');
                            var m1 = Regex.Match(address_values[0], @"\w+");
                            if (m1.Success)
                            {
                                p = m1.Value;
                                var m2 = Regex.Match(address_values[1], @"\w+");
                                if (m2.Success)
                                {
                                    c = m2.Value;
                                    var areas = region_shenlong.Where(w => w["name"].ToString().Contains(m2.Value)).ToList();
                                    if (areas != null && areas.Count() > 0)
                                    {
                                        var area_code = string.Join(",", areas.Select(s => s["code"].ToString()));
                                        area_codes.Add(area_code);
                                    }
                                }
                                else
                                {
                                    var areas = region_shenlong.Where(w => w["name"].ToString().Contains(m1.Value)).ToList();
                                    if (areas != null && areas.Count() > 0)
                                    {
                                        var area_code = string.Join(",", areas.Select(s => s["code"].ToString()));
                                        area_codes.Add(area_code);
                                    }
                                }
                            }
                        }
                        else
                        {
                            var m1 = Regex.Match(address, @"\w+");
                            if (m1.Success)
                            {
                                p = m1.Value;
                                var areas = region_shenlong.Where(w => w["name"].ToString().Contains(m1.Value));
                                if (areas != null && areas.Count() > 0)
                                {
                                    var area_code = string.Join(",", areas.Select(s => s["code"].ToString()));
                                    area_codes.Add(area_code);
                                }
                            }
                        }
                    }

                    if (address_list.Count() > 1)
                    {
                        p = string.Empty;
                        c = string.Empty;
                    }

                    if (area_codes.Count() > 0)
                    {
                        var all_area_code = string.Join(",", area_codes);
                        if (Regex.IsMatch(url, @"area=[\d,]+"))
                            url = Regex.Replace(url, @"area=[\d,]+", $"area={all_area_code}");
                        else
                            url = url += $"&area={all_area_code}";
                    }
                }
                #endregion
            }
            else if (url.Contains("xingyuip.com"))
            {
                #region xingyuip.com

                //if (query["format"] != null && query["format"].ToString().Equals("json"))
                //    format = IPFormat.JSON;
                //else
                //    format = IPFormat.TXT;

                if (count > 1)
                {
                    if (Regex.IsMatch(url, @"num=[\d]*"))
                        url = Regex.Replace(url, @"num=[\d]*", $"num={count}");
                    else
                        url = url += $"&num={count}";

                    //if(url.Contains("format="))
                    //    url = Regex.Replace(url, "format=txt", "format=json");
                    //else
                    //    url = url += $"&format=json";
                }

                if (job["address"] != null && !string.IsNullOrEmpty(job["address"].ToString()) && !job["address"].ToString().Equals("全部"))
                {
                    var addressList = job["address"]
                      .ToString()
                      .Split(new[] { "," }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(x => x.Trim())
                      .Where(x => !string.IsNullOrWhiteSpace(x))
                      .OrderBy(o => Guid.NewGuid()).ToList();

                    foreach (var item in addressList)
                    {
                        var address = item.Split(':');
                        if (address.Length == 0)
                            continue;

                        var m1 = Regex.Match(address[0], @"\w+");
                        if (!m1.Success)
                            continue;

                        var provinceName = m1.Value;
                        var areaProv = region_xingyuip.FirstOrDefault(w =>
                            w["name"] != null &&
                            w["name"].ToString().Contains(provinceName));
                        // 省份不存在，继续下一个
                        if (areaProv == null)
                            continue;

                        if (Regex.IsMatch(url, @"province=[\w]*[^&]?"))
                        {
                            url = Regex.Replace(
                                url,
                                @"province=[\w]*[^&]?",
                                $"province={areaProv["code"]}");
                        }
                        else
                        {
                            url += $"&province={areaProv["code"]}";
                        }
                        p = provinceName;

                        if (address.Length > 1)
                        {
                            var m2 = Regex.Match(address[1], @"\w+");
                            if (!m2.Success)
                                continue;

                            var cityName = m2.Value;

                            var areaCity = areaProv["cities"]?.FirstOrDefault(w =>
                                w["name"] != null &&
                                w["name"].ToString().Contains(cityName));
                            // 城市不存在，继续下一个
                            if (areaCity == null)
                                continue;

                            if (Regex.IsMatch(url, @"city=[\w]*[^&]?"))
                                url = Regex.Replace(url, @"city=[\w]*[^&]?", $"city={areaCity["code"]}");
                            else
                                url = url += $"&city={areaCity["code"]}";
                            c = cityName;
                        }

                        break;

                    }

                }
                #endregion
            }
            else if (url.Contains("51daili.com"))
            {
                #region 51daili.com

                //if (query["format"] != null && query["format"].ToString().Equals("json"))
                //    format = IPFormat.JSON;
                //else
                //    format = IPFormat.TXT;

                if (count > 1)
                {
                    if (Regex.IsMatch(url, @"qty=[\d]*"))
                        url = Regex.Replace(url, @"qty=[\d]*", $"qty={count}");
                    else
                        url = url += $"&qty={count}";

                    //if(url.Contains("format="))
                    //    url = Regex.Replace(url, "format=txt", "format=json");
                    //else
                    //    url = url += $"&format=json";
                }

                if (job["address"] != null && !string.IsNullOrEmpty(job["address"].ToString()) && !job["address"].ToString().Equals("全部"))
                {
                    var address_list = job["address"].ToString().Split(new string[] { "," }, StringSplitOptions.RemoveEmptyEntries);
                    var address = address_list[Math.Abs(Guid.NewGuid().GetHashCode()) % address_list.Length].Split(':');
                    var area_addr = string.Empty;
                    string area = string.Empty;
                    if (address.Length > 1)
                    {
                        var m1 = Regex.Match(address[0], @"\w+");
                        if (m1.Success)
                        {
                            p = m1.Value;
                            var area_prov = region_51daili.Where(w => w["provinceName"].ToString().Contains(m1.Value)).OrderByDescending(o => Convert.ToInt64(o["provinceCode"].ToString())).FirstOrDefault();
                            if (area_prov != null)
                            {
                                var m2 = Regex.Match(address[1], @"\w+");
                                if (m2.Success)
                                {
                                    c = m2.Value;
                                    var area_city = area_prov["mallCityList"].FirstOrDefault(w => w["cityName"].ToString().Contains(m2.Value));
                                    if (area_city != null)
                                    {
                                        if (Regex.IsMatch(url, @"regionCode=[\w]*[^&]?"))
                                            url = Regex.Replace(url, @"regionCode=[\w]*[^&]?", $"regionCode={area_city["cityCode"]}");
                                        else
                                            url = url += $"&regionCode={area_city["cityCode"]}";
                                    }
                                    else
                                    {
                                        if (Regex.IsMatch(url, @"regionCode=[\w]*[^&]?"))
                                            url = Regex.Replace(url, @"area=[\w]*[^&]?", $"regionCode={area_prov["provinceCode"]}");
                                        else
                                            url = url += $"&regionCode={area_prov["provinceCode"]}";
                                    }
                                }
                                else
                                {
                                    if (Regex.IsMatch(url, @"regionCode=[\w]*[^&]?"))
                                        url = Regex.Replace(url, @"area=[\w]*[^&]?", $"regionCode={area_prov["provinceCode"]}");
                                    else
                                        url = url += $"&regionCode={area_prov["provinceCode"]}";
                                }
                            }
                        }
                    }
                    else
                    {
                        var m1 = Regex.Match(address[0], @"\w+");
                        if (m1.Success)
                        {
                            p = m1.Value;
                            var area_prov = region_51daili.Where(w => w["provinceName"].ToString().Contains(m1.Value)).OrderByDescending(o => Convert.ToInt64(o["provinceCode"].ToString())).FirstOrDefault();
                            if (area_prov != null)
                            {
                                if (Regex.IsMatch(url, @"regionCode=[\w]*[^&]?"))
                                    url = Regex.Replace(url, @"regionCode=[\w]*[^&]?", $"regionCode={area_prov["provinceCode"]}");
                                else
                                    url = url += $"&regionCode={area_prov["provinceCode"]}";
                            }
                        }
                    }
                }
                #endregion
            }

            await _mutex.WaitAsync(token);
            try
            {
                using HttpResponseMessage response = await _client.GetAsync(url, token);
                response.EnsureSuccessStatusCode();
                string responseBody = await response.Content.ReadAsStringAsync(token);
                if (response.IsSuccessStatusCode)
                {
                    logger.Information("获取IP[{TaskId}]:{Address},{Url},{ResponseBody}", job["id"]?.ToString(), job["address"]?.ToString(), url, responseBody);
                    if (url.Contains("find.ipapiaddress.com") || url.Contains("xiaoxiongcloud.com") || url.Contains("find.dl321.net"))
                    {
                        var ipjson = (JObject)JsonConvert.DeserializeObject(responseBody.Trim());
                        var list = ipjson["list"].Select(s =>
                        {
                            return JObject.FromObject(new { ip = s["sever"], port = s["port"], realIp = s["ip"] });

                        }).ToList();

                        var jo = new JObject();
                        jo["data"] = JArray.FromObject(list);
                        jo["serialNo"] = url;
                        jo["p"] = p;
                        jo["c"] = c;
                        return JsonConvert.SerializeObject(jo);
                    }
                    else
                    {
                        return JsonConvert.SerializeObject(JObject.FromObject(new { data = responseBody.Trim(), p = p, c = c }));
                    }
                }
                else
                {
                    logger.Information("任务[{TaskId}]:{Address},{Url},{StatusCode}", job["id"]?.ToString(), job["address"]?.ToString(), url, response.StatusCode);
                    return null;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (HttpRequestException ex)
            {
                logger.Error(ex, "任务[{TaskId}]:{Address},{Url}", job["id"]?.ToString(), job["address"]?.ToString(), url);
                log.Write(ex.Message);
                return null;
            }
            catch (Exception ex)
            {
                logger.Error(ex, "任务[{TaskId}]:{Address},{Url}", job["id"]?.ToString(), job["address"]?.ToString(), url);
                log.Write(ex.Message);
                return null;
            }
            finally
            {
                await Task.Delay(50);
                _mutex.Release();
            }
        }
    }
}
