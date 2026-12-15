using System;
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MainClient.Common;

namespace MainClient.Services
{
    internal sealed class TaskApiService(AppSetting setting, IHttpClientFactory factory, RunLog log)
    {
        internal JArray ParseBatch(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                log.Write("获取任务失败，接口未返回内容");
                return null;
            }

            JArray tasks = null;
            if (content == "empty")
                tasks = new JArray();
            else
            {
                try { tasks = JObject.Parse(content)["task"] as JArray; }
                catch (JsonException ex) { Debug.WriteLine(ex.Message); }
            }

            // 每次读取只记录一次接口返回的原始条数，倍速投递不重复计数。
            log.Write(tasks == null ? "获取任务失败，返回格式有误" : $"本次获取 {tasks.Count} 条任务");
            return tasks;
        }

        public JArray ReadBatch() => ParseBatch(CommonHelper.HttpGet($"{setting.TaskApiUrl}?type=1&action=getTask&task={setting.TaskIdentify}&test=0&_t={DateTime.Now.Ticks}"));

        public Task<string> UpdateTaskAllNum(string taskId, CancellationToken token) => UpdateAsync("update-task-all-num", taskId, token);
        public Task<string> UpdateTaskClickNum(string taskId, CancellationToken token) => UpdateAsync("update-task-click-num", taskId, token);

        private async Task<string> UpdateAsync(string action, string taskId, CancellationToken token)
        {
            using var client = factory.CreateClient();
            using var response = await client.GetAsync($"{setting.TaskApiUrl}?action={action}&taskid={taskId}&_t={DateTime.Now.Ticks}", token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(token);
        }
    }
}
