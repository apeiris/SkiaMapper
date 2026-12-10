using SkiaMapper.Controls;
using SkiaMapper.Models;
using System;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Schema;
using System.Xml.Serialization;
using System.Drawing;
using System.Runtime.CompilerServices;

namespace SkiaMapper {
    public partial class MainForm : Form {
        private static MainForm? _activeInstance;
        private static string _xsltPath = string.Empty;

        public static string SourcePath { get; set; } = string.Empty;
        public static string DestinationPath { get; set; } = string.Empty;
        public static string XsltPath {
            get => _xsltPath;
            set {
                _xsltPath = value ?? string.Empty;
                _activeInstance?.UpdateWindowTitle();
            }
        }
        private string repositorySourcePath = string.Empty;
        private string repositoryDestinationPath = string.Empty;

        public static Action<string, string, string>? LogSink { get; private set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        [Browsable(false)]
        public string RepositorySourcePath {
            get => repositorySourcePath;
            set {
                repositorySourcePath = value;
                SourcePath = value;
                if (txtRepositorySource != null && txtRepositorySource.Text != value) {
                    txtRepositorySource.Text = value;
                }
            }
        }
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        [Browsable(false)]
        public string RepositoryDestinationPath {
            get => repositoryDestinationPath;
            set {
                repositoryDestinationPath = value;
                DestinationPath = value;
                if (txtRepositoryDestination != null && txtRepositoryDestination.Text != value) {
                    txtRepositoryDestination.Text = value;
                }
            }
        }




        public void AppendLog(string message, string level = "INFO", [CallerMemberName] string caller = "",[CallerFilePath] string filePath = "") {
            if (rtbLog == null || rtbLog.IsDisposed) return;

            if (rtbLog.InvokeRequired) {
                rtbLog.BeginInvoke(new Action(() => AppendLog(message, level, caller, filePath)));
                return;
            }

            Color levelColor = level.ToUpperInvariant() switch {
                "ERROR" => Color.FromArgb(248, 113, 113), // Red
                "WARN" => Color.FromArgb(250, 204, 21),  // Yellow
                "XSLT" => Color.FromArgb(56, 189, 248),  // Cyan
                "ROSLYN" => Color.FromArgb(192, 132, 252), // Purple
                _ => Color.FromArgb(74, 222, 128)   // Green (INFO)
            };

            string timestamp = $"[{DateTime.Now:HH:mm:ss.fff}] ";
            string badge = $"[{level.ToUpperInvariant()}] ";
            string callerTag = string.IsNullOrWhiteSpace(caller) ? "" : $"[{caller}] ";

            rtbLog.SelectionStart = rtbLog.TextLength;
            rtbLog.SelectionLength = 0;

            rtbLog.SelectionColor = Color.Gray;
            rtbLog.AppendText(timestamp);

            rtbLog.SelectionColor = levelColor;
            rtbLog.AppendText(badge);

            if (!string.IsNullOrEmpty(callerTag)) {
                rtbLog.SelectionColor = Color.FromArgb(148, 163, 184);
                rtbLog.AppendText(callerTag);
            }

            rtbLog.SelectionColor = Color.FromArgb(228, 228, 231);
            rtbLog.AppendText(message + Environment.NewLine);

            if (chkAutoScroll.Checked) {
                rtbLog.SelectionStart = rtbLog.TextLength;
                rtbLog.ScrollToCaret();
            }
        }
        public MainForm() {
            InitializeComponent();
            _activeInstance = this;
            LogSink = (msg, level, caller) => AppendLog(msg, level, caller);
            WireEvents();
        }

        public void UpdateWindowTitle() {
            if (IsDisposed) return;
            if (InvokeRequired) {
                BeginInvoke(new Action(UpdateWindowTitle));
                return;
            }
            const string baseTitle = "SkiaMapper ";
            string xsltName = !string.IsNullOrWhiteSpace(_xsltPath) ? Path.GetFileName(_xsltPath) : string.Empty;
            Text = string.IsNullOrEmpty(xsltName) ? baseTitle : $"{baseTitle} [{xsltName}]";
        }
        private void WireEvents() {
            txtRepositorySource.TextChanged += (s, e) => {
                repositorySourcePath = txtRepositorySource.Text;
                SourcePath = txtRepositorySource.Text;
            };

            txtRepositoryDestination.TextChanged += (s, e) => {
                repositoryDestinationPath = txtRepositoryDestination.Text;
                DestinationPath = txtRepositoryDestination.Text;
            };

            txtXsltFile.TextChanged += (s, e) => {
                XsltPath = txtXsltFile.Text;
            };

            btnBrowseSource.Click += (s, e) => BrowseForFile(isSource: true);
            btnBrowseDestination.Click += (s, e) => BrowseForFile(isSource: false);
            btnBrowseXslt.Click += (s, e) => BrowseForFile(isSource: false, ftypes: "XSLT Files (*.xslt)|*.xslt|All Files (*.*)|*.*");

            btnClearLog.Click += (s, e) => rtbLog.Clear();

        }
        private static string WorkspaceStateFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkiaMapper",
            "last_workspace.xml");

        protected override void OnLoad(EventArgs e) {
            base.OnLoad(e);
            // Guard against running file IO/Roslyn parsing during Visual Studio design mode
            if (LicenseManager.UsageMode == LicenseUsageMode.Designtime || DesignMode) {
                return;
            }
            string path = AppDomain.CurrentDomain.BaseDirectory;
            string defaultSource = Path.Combine(path, "850_POMultiline.xml");
            string defaultDest = Path.Combine(path, "outputSchema.xml");
            string defaultXslt = Path.Combine(path, "Transform.xslt");
            EnsureSpecimenFilesExist(defaultSource, defaultDest);
            LoadBuiltInFunctoids();

            if (mapperControl.LoadWorkspaceFromFile(WorkspaceStateFilePath, out var loadedState)) {
                if (loadedState != null) {
                    ApplyWindowLayout(loadedState);
                }
                RepositorySourcePath = SourcePath;
                RepositoryDestinationPath = DestinationPath;
                if (string.IsNullOrEmpty(XsltPath)) XsltPath = defaultXslt;
                AppendLog($"Restored previous workspace ({WorkspaceStateFilePath})");
                return;
            }

            if (string.IsNullOrEmpty(RepositorySourcePath)) RepositorySourcePath = defaultSource;
            if (string.IsNullOrEmpty(RepositoryDestinationPath)) RepositoryDestinationPath = defaultDest;
            if (string.IsNullOrEmpty(XsltPath)) XsltPath = defaultXslt;
            if (File.Exists(defaultSource)) {
                SchemaNode? sroot = LoadSchemaFromFile(defaultSource);
                if (sroot != null) {
                    mapperControl.SourceRoot = sroot;
                   
                    AppendLog($"Loaded source schema root: {sroot.Name} ({defaultSource})");

                }
                SchemaNode? droot = LoadSchemaFromFile(defaultDest);

                

                if (droot != null) {
                    mapperControl.DestinationRoot = droot;
                    AppendLog($"Loaded destination schema root: {droot.Name} ({defaultDest})");
                }
             


                mapperControl.Invalidate();
                
            }
        }

        private void ApplyWindowLayout(MappingProjectState state) {
            if (state.WindowWidth > 100 && state.WindowHeight > 100) {
                var bounds = new Rectangle(state.WindowLeft, state.WindowTop, state.WindowWidth, state.WindowHeight);
                if (Array.Exists(Screen.AllScreens, s => s.WorkingArea.IntersectsWith(bounds))) {
                    StartPosition = FormStartPosition.Manual;
                    Bounds = bounds;
                }
            }

            if (state.WindowState == (int)FormWindowState.Maximized) {
                WindowState = FormWindowState.Maximized;
            }

            if (state.BottomLogHeight >= 60 && panelBottomLog != null) {
                panelBottomLog.Height = state.BottomLogHeight;
            }

            if (tcMain != null && state.ActiveTabIndex >= 0 && state.ActiveTabIndex < tcMain.TabCount) {
                tcMain.SelectedIndex = state.ActiveTabIndex;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (LicenseManager.UsageMode == LicenseUsageMode.Designtime || DesignMode) {
                base.OnFormClosing(e);
                return;
            }

            if (mapperControl != null && mapperControl.IsDestinationModified) {
                string destName = !string.IsNullOrWhiteSpace(DestinationPath)
                    ? Path.GetFileName(DestinationPath)
                    : "Destination Document";
                var result = MessageBox.Show(
                    this,
                    $"The destination document '{destName}' has unsaved changes.\n\nDo you want to save changes before exiting?",
                    "Unsaved Destination Document",
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning);

                if (result == DialogResult.Cancel) {
                    e.Cancel = true;
                    return;
                }
                if (result == DialogResult.Yes && !mapperControl.SaveDestinationDocument()) {
                    e.Cancel = true;
                    return;
                }
            }

            base.OnFormClosing(e);

            try {
                if (mapperControl != null) {
                    var state = mapperControl.BuildProjectState();
                    var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                    state.WindowLeft = bounds.Left;
                    state.WindowTop = bounds.Top;
                    state.WindowWidth = bounds.Width;
                    state.WindowHeight = bounds.Height;
                    state.WindowState = (int)(WindowState == FormWindowState.Minimized ? FormWindowState.Normal : WindowState);
                    state.BottomLogHeight = panelBottomLog?.Height ?? 0;
                    state.ActiveTabIndex = tcMain?.SelectedIndex ?? 0;
                    mapperControl.SaveProjectState(state, WorkspaceStateFilePath);
                }
            } catch (Exception ex) {
                AppendLog($"Failed to save workspace on exit: {ex.Message}", "WARN");
            }
        }
        private void LoadBuiltInFunctoids() {
            try {
                string functoidsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BuiltInFunctoids.xml");

                if (!File.Exists(functoidsPath)) return;

                XmlSerializer serializer = new XmlSerializer(typeof(FunctoidContainer));
                using (StreamReader reader = new StreamReader(functoidsPath)) {
                    FunctoidContainer? container = (FunctoidContainer?)serializer.Deserialize(reader);

                    if (container != null) {
                        mapperControl?.ActiveFunctoids.Clear();
                        if (mapperControl != null) mapperControl.FunctoidCategories = container.Categories;

                        if (container.Functoids != null) {
                            foreach (var functoidDef in container.Functoids) {
                                if (string.IsNullOrWhiteSpace(functoidDef.ScriptTemplate)) {
                                    functoidDef.InputParametersCount = 1;
                                    continue;
                                }

                                var constraints = FunctoidAnalyzer.AnalyzeTemplate(functoidDef.ScriptTemplate);
                                functoidDef.InputParametersCount = constraints.InitialSlots;
                            }
                        }

                        if (mapperControl != null) mapperControl.AvailableFunctoids = container?.Functoids ?? new();
                        mapperControl?.Invalidate();
                        AppendLog($"Loaded functoids catalog: {functoidsPath}", "INFO", nameof(LoadBuiltInFunctoids));
                    }
                }
            } catch (Exception ex) {
                AppendLog($"Error processing functoids catalog: {ex.Message}", "ERROR");
                MessageBox.Show($"Error processing functoids catalog: {ex.Message}",
                                "Functoid Layout Sync Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        private void BrowseForFile(bool isSource, string ftypes = "XML Files (*.xml)|*.xml|All Files (*.*)|*.*") {
            using (OpenFileDialog ofd = new OpenFileDialog()) {
                ofd.Filter = ftypes;
                ofd.Title = isSource ? "Select Source XML Schema" : "Select File";

                string currentPath = isSource ? RepositorySourcePath : RepositoryDestinationPath;
                if (!string.IsNullOrEmpty(currentPath) && File.Exists(currentPath)) {
                    ofd.InitialDirectory = Path.GetDirectoryName(currentPath);
                    ofd.FileName = Path.GetFileName(currentPath);
                }

                if (ofd.ShowDialog() == DialogResult.OK) {
                    if (isSource) {
                        RepositorySourcePath = ofd.FileName;
                    } else {
                        RepositoryDestinationPath = ofd.FileName;
                    }

                }
            }
        }
        public static XmlDocument LoadXmlDocumentWithFallback(string filePath, bool preserveWhitespace = false) {
            var doc = new XmlDocument { PreserveWhitespace = preserveWhitespace };
            try {
                doc.Load(filePath);
            } catch (XmlException xmlEx) when (xmlEx.Message.Contains("byte order mark", StringComparison.OrdinalIgnoreCase)) {
                doc.LoadXml(File.ReadAllText(filePath, System.Text.Encoding.UTF8));
            }
            return doc;
        }

        public static SchemaNode? LoadSchemaFromFile(string filePath) {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return null;
            try {
                XmlDocument doc = LoadXmlDocumentWithFallback(filePath);

                if (doc.DocumentElement == null) return null;

                // Check if the file is a formal W3C XSD schema vs. an XML instance
                bool isXsdSchema = doc.DocumentElement.LocalName == "schema" ||
                                   doc.DocumentElement.NamespaceURI == "http://www.w3.org/2001/XMLSchema";

                if (isXsdSchema) {
                    return LoadSchemaFromXsd(filePath);  
                    LogSink?.Invoke($"Parsing {(isXsdSchema ? "XSD" : "XML")} schema: {Path.GetFileName(filePath)}", "INFO", nameof(LoadSchemaFromFile));
         
                } else {
                    // Programmatically convert XML instance into SchemaNode tree
                    string xsdFile = Path.ChangeExtension(filePath, ".xsd");
                    SchemaNode xsdNode = BuildSchemaTreeFromXmlStatic(doc.DocumentElement, 0);

                    SchemaNodeToXsdExporter.ExportSchemaNodeToXsd(xsdNode, xsdFile);

                    return xsdNode;
                }
            } catch (Exception ex) {
                LogSink?.Invoke($"Failed to parse schema from {filePath}: {ex.Message}", "ERROR", nameof(LoadSchemaFromFile));
                ErrorHelper.HandleException(ex, $"Failed to parse schema from file:\n{ex.Message}");
                return null;
            }
        }


   
        private static SchemaNode? LoadSchemaFromXsd(string xsdPath) {
            try {
                using (FileStream fs = new FileStream(xsdPath, FileMode.Open, FileAccess.Read)) {
                    XmlSchema schema = XmlSchema.Read(fs, null);
                    if (schema == null) return null;

                    // CRITICAL: Compile the schema to resolve named types (ISAType, FunctionGroupType, etc.)
                    schema.Compile(null);

                    // Find the root element in the schema items
                    foreach (XmlSchemaObject item in schema.Items) {
                        if (item is XmlSchemaElement element) {
                            return BuildSchemaNodeFromXsdElement(element, 0);
                        }
                    }
                }
            } catch (Exception ex) {
                //  MessageBox.Show($"Failed to parse XSD file:\n{ex.Message}", "XSD Parse Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ErrorHelper.HandleException(ex, "Failed to parse xsd file");

            }
            return null;
        }
        private static SchemaNode BuildSchemaNodeFromXsdElement(XmlSchemaElement element, int currentDepth) {
            string nodeName = element.Name ?? element.QualifiedName.Name;

            SchemaNode treeNode = new SchemaNode {
                Name = nodeName,
                IsAttribute = false,
                IsExpanded = true,
                Depth = currentDepth
            };

            if (element.ElementSchemaType is XmlSchemaComplexType complexType) {
                // Extract attributes
                if (complexType.AttributeUses != null) {
                    foreach (XmlSchemaAttribute attr in complexType.AttributeUses.Values) {
                        string attrName = attr.Name ?? attr.QualifiedName.Name;
                        treeNode.Children.Add(new SchemaNode {
                            Name = $"@{attrName}",
                            IsAttribute = true,
                            IsExpanded = false,
                            Depth = currentDepth + 1
                        });
                    }
                }

                // Extract child elements from content particles (sequences, choices, etc.)
                if (complexType.ContentTypeParticle is XmlSchemaParticle particle) {
                    ProcessXsdParticle(particle, treeNode, currentDepth + 1);
                }
            }

            return treeNode;
        }
        private static void ProcessXsdParticle(XmlSchemaParticle particle, SchemaNode parentNode, int currentDepth) {
            if (particle is XmlSchemaGroupBase groupBase) {
                foreach (XmlSchemaObject item in groupBase.Items) {
                    if (item is XmlSchemaElement childElement) {
                        parentNode.Children.Add(BuildSchemaNodeFromXsdElement(childElement, currentDepth));
                    } else if (item is XmlSchemaParticle nestedParticle) {
                        ProcessXsdParticle(nestedParticle, parentNode, currentDepth);
                    }
                }
            }
        }
        public static SchemaNode BuildSchemaTreeFromXmlStatic(XmlElement element, int depth = 0) {
            // If it's a generic container like <Loop>, append its LoopId for clear visibility in the UI tree
            string displayName = element.Name;
            string loopId = element.GetAttribute("LoopId");
            if (!string.IsNullOrEmpty(loopId)) {
                displayName = $"Loop [{loopId}]";
            }

            SchemaNode node = new SchemaNode {
                Name = displayName,
                IsAttribute = false,
                IsExpanded = true,
                Depth = depth
            };

            // 1. Extract XML Attributes (including LoopId, Name, segment-terminator, etc.)
            foreach (XmlAttribute attr in element.Attributes) {
                node.Children.Add(new SchemaNode {
                    Name = $"@{attr.Name}",
                    IsAttribute = true,
                    IsExpanded = false,
                    Depth = depth + 1
                });
            }

            // 2. Merge unique child signatures so repeated siblings (e.g. multiple <HI> segments)
            // contribute the full union of their child elements (HI0103, HI0104, HI0105, HI02, etc.).
            var childBySignature = new Dictionary<string, SchemaNode>();

            foreach (XmlNode childNode in element.ChildNodes) {
                if (childNode is XmlElement childElement) {
                    string childName = childElement.Name;
                    string childLoopId = childElement.GetAttribute("LoopId");

                    // Create a unique signature so <Loop LoopId="N1"> and <Loop LoopId="PO1"> are treated as distinct nodes
                    string signature = string.IsNullOrEmpty(childLoopId) ? childName : $"{childName}_{childLoopId}";
                    SchemaNode parsedChild = BuildSchemaTreeFromXmlStatic(childElement, depth + 1);

                    if (!childBySignature.TryGetValue(signature, out SchemaNode? existingChild)) {
                        childBySignature[signature] = parsedChild;
                        node.Children.Add(parsedChild);
                    } else {
                        MergeSchemaNodes(existingChild, parsedChild);
                    }
                }
            }

            if (depth == 0 && string.Equals(node.Name, "Interchange", StringComparison.OrdinalIgnoreCase)) {
                NestX12EnvelopeUnderIsa(node);
            }

            return node;
        }

        private static void NestX12EnvelopeUnderIsa(SchemaNode interchangeNode) {
            var isaNode = interchangeNode.Children.FirstOrDefault(c =>
                !c.IsAttribute && string.Equals(c.Name, "ISA", StringComparison.OrdinalIgnoreCase));
            if (isaNode == null) return;

            var siblingsToNest = interchangeNode.Children
                .Where(c => !c.IsAttribute && c != isaNode)
                .ToList();
            if (siblingsToNest.Count == 0) return;

            foreach (var child in siblingsToNest) {
                interchangeNode.Children.Remove(child);
                IncrementNodeDepth(child, 1);
                isaNode.Children.Add(child);
            }
        }

        private static void IncrementNodeDepth(SchemaNode node, int delta) {
            node.Depth += delta;
            if (node.Children == null) return;
            foreach (var child in node.Children) {
                IncrementNodeDepth(child, delta);
            }
        }

        private static void MergeSchemaNodes(SchemaNode target, SchemaNode source) {
            foreach (var srcChild in source.Children) {
                var existing = target.Children.FirstOrDefault(c =>
                    c.IsAttribute == srcChild.IsAttribute &&
                    string.Equals(c.Name, srcChild.Name, StringComparison.Ordinal));
                if (existing == null) {
                    target.Children.Add(srcChild);
                } else {
                    MergeSchemaNodes(existing, srcChild);
                }
            }
        }
        private SchemaNode BuildSchemaTreeFromXml(XmlElement xmlElement, int currentDepth = 0) {
            string nodeDisplayName = string.IsNullOrEmpty(xmlElement.Prefix)
                ? xmlElement.LocalName
                : $"{xmlElement.Prefix}:{xmlElement.LocalName}";

            SchemaNode treeNode = new SchemaNode {
                Name = nodeDisplayName,
                IsAttribute = false,
                IsExpanded = true,
                Depth = currentDepth
            };

            if (xmlElement.Attributes != null) {
                foreach (XmlAttribute attr in xmlElement.Attributes) {
                    if (attr.Prefix == "xmlns" || attr.LocalName == "xmlns") continue;

                    string attrDisplayName = string.IsNullOrEmpty(attr.Prefix)
                        ? $"@{attr.LocalName}"
                        : $"@{attr.Prefix}:{attr.LocalName}";

                    treeNode.Children.Add(new SchemaNode {
                        Name = attrDisplayName,
                        IsAttribute = true,
                        IsExpanded = false,
                        Depth = currentDepth + 1
                    });
                }
            }

            foreach (XmlNode childXml in xmlElement.ChildNodes) {
                if (childXml is XmlElement childElement) {
                    SchemaNode childTreeNode = BuildSchemaTreeFromXml(childElement, currentDepth + 1);
                    treeNode.Children.Add(childTreeNode);
                }
            }

            return treeNode;
        }
        private void EnsureSpecimenFilesExist(string sourcePath, string destPath) {
            if (!File.Exists(sourcePath)) {
                string rawSourceXml = @"<?xml version=""1.0"" encoding=""utf-8""?>
                        <s0:SourceProfile xmlns:s0=""http://SchemaSample.SourceProfile"">
                        <Id>USR-1042</Id>
                          <FirstName>Jane</FirstName>
                          <LastName>Doe</LastName>
                          <BirthDate>1992-05-15</BirthDate>
                          <PostalCode>90210</PostalCode>
                        </s0:SourceProfile>";
                File.WriteAllText(sourcePath, rawSourceXml);
                LogSink?.Invoke($"Saved specimen source file: {sourcePath}", "INFO", nameof(EnsureSpecimenFilesExist));
            }

            if (!File.Exists(destPath)) {
                string rawDestXml = @"<ns0:DestinationUser xmlns:ns0=""http://SchemaSample.DestinationUser"">
                                        <UserId>USR-1042</UserId>
                                        <UserId_Plus_1000></UserId_Plus_1000>
                                        <FullName>Jane Doe</FullName>
                                        <Age>34</Age>
                                        <Zip>90210</Zip>
                                        <Zip_Firstname></Zip_Firstname>
                                        <Age_Plus_10_Days></Age_Plus_10_Days>
                                        <One_Plus_Two></One_Plus_Two>
                                        <Ten_Into_Three></Ten_Into_Three>
                                        </ns0:DestinationUser>";
                File.WriteAllText(destPath, rawDestXml);
                LogSink?.Invoke($"Saved specimen destination file: {destPath}", "INFO", nameof(EnsureSpecimenFilesExist));
            }
        }


        public static class SchemaStorageHelper {
            // Save the SchemaNode tree to a JSON file
            public static void SaveSchemaToFile(SchemaNode rootNode, string filePath) {
                var options = new JsonSerializerOptions {
                    WriteIndented = true, // Makes the saved file human-readable
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase
                };

                string jsonString = JsonSerializer.Serialize(rootNode, options);
                File.WriteAllText(filePath, jsonString);
                LogSink?.Invoke($"Saved JSON schema: {filePath}", "INFO", nameof(SaveSchemaToFile));
            }

            // Load the SchemaNode tree back from a JSON file
            public static SchemaNode? LoadSavedSchema(string filePath) {
                if (!File.Exists(filePath)) return null;

                string jsonString = File.ReadAllText(filePath);
                LogSink?.Invoke($"Loaded JSON schema: {filePath}", "INFO", nameof(LoadSavedSchema));
                var options = new JsonSerializerOptions {
                    PropertyNameCaseInsensitive = true
                };

                return JsonSerializer.Deserialize<SchemaNode>(jsonString, options);
            }
        }
    }
}