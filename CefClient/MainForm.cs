using CefClient.Common;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CefClient
{
    public partial class MainForm : Form
    {
        private readonly BrowserSessionManager sessions;
        public MainForm() : this(new BrowserSessionManager()) { }

        internal MainForm(BrowserSessionManager sessions)
        {
            InitializeComponent();
            SharedUi.WindowLayout.Configure(this, new System.Drawing.Size(360, 220), LayoutToolbar);
            this.sessions = sessions;
            sessions.Log += LogWriteLine;
        }
        public void LogWriteLine(string message)
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired) { BeginInvoke(new MethodInvoker(() => LogWriteLine(message))); return; }
            LogTextBox.AppendText($"{DateTime.Now:[HH:mm:ss]} {message}{Environment.NewLine}");
            LogTextBox.ScrollToCaret();
        }
        private void LayoutToolbar()
        {
            int gap = LogicalToDeviceUnits(8);
            int height = Math.Max(textBox1.PreferredHeight, buttonStart.PreferredSize.Height);
            panel_container.Height = height + gap * 2;
            label1.Location = new System.Drawing.Point(gap, (panel_container.Height - label1.Height) / 2);
            int width = Math.Max(buttonStart.PreferredSize.Width, LogicalToDeviceUnits(80));
            buttonStart.SetBounds(ClientSize.Width - gap - width, gap, width, height);
            textBox1.SetBounds(label1.Right + gap, (panel_container.Height - textBox1.Height) / 2,
                Math.Max(1, buttonStart.Left - label1.Right - gap * 2), textBox1.PreferredHeight);
        }

        private void MainForm_Load(object sender, EventArgs e) { }
        private static async Task<string> GetIp(string url)
        {
            HttpClient httpClient = new HttpClient();
            HttpResponseMessage response = await httpClient.GetAsync(url);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
        private async Task<string> GetDev(string type = "android")
        {
            var client = new HttpClient();
            try
            {
                HttpResponseMessage response = await client.GetAsync($"http://117.21.200.18:9000/api/getdev.php?type={type}&count=1&t={System.DateTime.Now.Ticks}");
                response.EnsureSuccessStatusCode();
                string responseBody = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode)
                {
                    return responseBody;
                }
                else
                {
                    return null;
                }
            }
            catch (HttpRequestException ex)
            {
                Debug.WriteLine(ex.Message);
                return null;
            }
        }
        private async Task<string> GetTask(string name)
        {
            var client = new HttpClient();
            try
            {

                HttpResponseMessage response = await client.GetAsync($"http://117.21.200.148/client-v5.php?type=1&action=getTask&task={name}&test=0&_t={System.DateTime.Now.Ticks}");
                response.EnsureSuccessStatusCode();
                string responseBody = await response.Content.ReadAsStringAsync();
                if (response.IsSuccessStatusCode)
                {
                    return responseBody;
                }
                else
                {
                    return null;
                }
            }
            catch (HttpRequestException ex)
            {
                Debug.WriteLine(ex.Message);
                return null;
            }
        }





        private void buttonStart_Click(object sender, EventArgs e)
        {
            if (string.IsNullOrWhiteSpace(textBox1.Text))
            {
                return;
            }
            //var url = "http://stat1.121o.com?from=cs";
            Task.Factory.StartNew(async () =>
            {
                var content = await GetTask("6_test");
                var task = JObject.Parse(content)["task"][0];
                var dev = JObject.Parse((await GetDev("win")))["data"][0];
                //var dev = JObject.Parse(Properties.Resources.dev_win);
                //dev["devicePixelRatio"] = 1.5;
                //var args = JObject.Parse(Properties.Resources.JS_ARGS);
                var args = new JObject();

                args["task"] = task;
                args["dev"] = dev;
                args["url"] = task["url"];
                args["referer"] = task["referer"];
                args["click_jump"] = true;
                args["isProxyMode"] = false;
                args["isHiddenMode"] = false;
                args["proxy_server"] = null;
                args["os"] = 7;
                args["showDevTools"] = false;
                this.BeginInvoke(new MethodInvoker(() => sessions.Start(null, args, false)));

            });

        }
    }
}
