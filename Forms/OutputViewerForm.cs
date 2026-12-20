using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;

namespace SkiaMapper.Forms {
    public class OutputViewerForm : Form {
        private readonly WebBrowser webBrowser;
        private readonly TextBox rawTextBox;

        public string RawText => rawTextBox.Text;
        public int ElementCount { get; }

        public OutputViewerForm(string filePath, string title) {
            string baseTitle = string.IsNullOrWhiteSpace(title) ? "Schema Viewer" : title;
            Text = baseTitle;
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
                string content = File.ReadAllText(filePath, Encoding.UTF8);
                rawTextBox.Text = content;
                rawTextBox.SelectionStart = 0;
                rawTextBox.SelectionLength = 0;

                ElementCount = CountXmlElements(content);
                if (ElementCount > 0) {
                    Text = $"{baseTitle} ({ElementCount:N0} elements)";
                }

                webBrowser.Navigate(Path.GetFullPath(filePath));
            }
        }

        public static int CountXmlElements(string xmlContent) {
            if (string.IsNullOrWhiteSpace(xmlContent)) return 0;
            try {
                var doc = XDocument.Parse(xmlContent);
                return doc.Descendants().Count();
            } catch {
                return 0;
            }
        }
    }
}