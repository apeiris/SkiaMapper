using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace SkiaMapper.Forms {
    public class OutputViewerForm : Form {
        private readonly WebBrowser webBrowser;
        private readonly TextBox rawTextBox;

        public string RawText => rawTextBox.Text;

        public OutputViewerForm(string filePath, string title) {
            Text = string.IsNullOrWhiteSpace(title) ? "Schema Viewer" : title;
            Width = 800;
            Height = 600;
            StartPosition = FormStartPosition.CenterParent;

            var tabControl = new TabControl {
                Dock = DockStyle.Fill
            };

            var rawTab = new TabPage("Raw Text");
            rawTextBox = new TextBox {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                Font = new Font("Consolas", 10f),
                BackColor = Color.White
            };
            rawTab.Controls.Add(rawTextBox);

            var treeTab = new TabPage("XML Tree");
            webBrowser = new WebBrowser {
                Dock = DockStyle.Fill
            };
            treeTab.Controls.Add(webBrowser);

            tabControl.TabPages.Add(rawTab);
            tabControl.TabPages.Add(treeTab);
            Controls.Add(tabControl);

            if (File.Exists(filePath)) {
                rawTextBox.Text = File.ReadAllText(filePath, Encoding.UTF8);
                rawTextBox.SelectionStart = 0;
                rawTextBox.SelectionLength = 0;
                webBrowser.Navigate(Path.GetFullPath(filePath));
            }
        }
    }
}