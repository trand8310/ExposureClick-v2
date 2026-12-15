namespace CefClient
{
    partial class MainForm
    {
        /// <summary>
        /// Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        /// Required method for Designer support - do not modify
        /// the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(MainForm));
            LogTextBox = new System.Windows.Forms.TextBox();
            buttonStart = new System.Windows.Forms.Button();
            panel_container = new System.Windows.Forms.Panel();
            textBox1 = new System.Windows.Forms.TextBox();
            label1 = new System.Windows.Forms.Label();
            panel_container.SuspendLayout();
            SuspendLayout();
            // 
            // LogTextBox
            // 
            LogTextBox.Dock = System.Windows.Forms.DockStyle.Fill;
            LogTextBox.Location = new System.Drawing.Point(0, 41);
            LogTextBox.Margin = new System.Windows.Forms.Padding(4, 2, 4, 2);
            LogTextBox.Multiline = true;
            LogTextBox.Name = "LogTextBox";
            LogTextBox.ScrollBars = System.Windows.Forms.ScrollBars.Both;
            LogTextBox.Size = new System.Drawing.Size(681, 391);
            LogTextBox.TabIndex = 4;
            LogTextBox.WordWrap = false;
            // 
            // buttonStart
            // 
            buttonStart.Location = new System.Drawing.Point(573, 3);
            buttonStart.Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);
            buttonStart.Name = "buttonStart";
            buttonStart.Size = new System.Drawing.Size(79, 32);
            buttonStart.TabIndex = 9;
            buttonStart.Text = "测试";
            buttonStart.UseVisualStyleBackColor = true;
            buttonStart.Click += buttonStart_Click;
            // 
            // panel_container
            // 
            panel_container.Controls.Add(label1);
            panel_container.Controls.Add(textBox1);
            panel_container.Controls.Add(buttonStart);
            panel_container.Dock = System.Windows.Forms.DockStyle.Top;
            panel_container.Location = new System.Drawing.Point(0, 0);
            panel_container.Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);
            panel_container.Name = "panel_container";
            panel_container.Size = new System.Drawing.Size(681, 41);
            panel_container.TabIndex = 10;
            // 
            // textBox1
            // 
            textBox1.Location = new System.Drawing.Point(49, 8);
            textBox1.Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);
            textBox1.Name = "textBox1";
            textBox1.Size = new System.Drawing.Size(516, 23);
            textBox1.TabIndex = 10;
            textBox1.Text = resources.GetString("textBox1.Text");
            // 
            // label1
            // 
            label1.AutoSize = true;
            label1.Location = new System.Drawing.Point(12, 12);
            label1.Margin = new System.Windows.Forms.Padding(4, 0, 4, 0);
            label1.Name = "label1";
            label1.Size = new System.Drawing.Size(34, 17);
            label1.TabIndex = 11;
            label1.Text = "URL:";
            // 
            // MainForm
            // 
            AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            ClientSize = new System.Drawing.Size(681, 432);
            Controls.Add(LogTextBox);
            Controls.Add(panel_container);
            Margin = new System.Windows.Forms.Padding(4, 3, 4, 3);
            Name = "MainForm";
            StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            Text = "曝光浏览器";
            Load += MainForm_Load;
            panel_container.ResumeLayout(false);
            panel_container.PerformLayout();
            ResumeLayout(false);
            PerformLayout();

        }

        #endregion
        private System.Windows.Forms.TextBox LogTextBox;
        private System.Windows.Forms.Button buttonStart;
        private System.Windows.Forms.Panel panel_container;
        private System.Windows.Forms.TextBox textBox1;
        private System.Windows.Forms.Label label1;
    }
}
