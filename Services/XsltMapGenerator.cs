using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SkiaMapper.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using System.Xml.Linq;

namespace SkiaMapper.Services {
    /// <summary>
    /// Decoupled compilation engine that walks the visual canvas topology backward 
    /// from Destination endpoints using your native ConnectionEndpoint types.
    /// </summary>
    public class XsltMapGenerator {
        private readonly ObservableCollection<FunctoidInstance> _activeFunctoids;
        private readonly ObservableCollection<MappingConnection> _connections;
        private readonly Dictionary<Guid, Dictionary<int, string>> _instanceFallbackParameterCache;
        private readonly Dictionary<Guid, PdfMarkedRegion> _regionsById;
        private readonly HashSet<Guid> _loopParentIds;
        private readonly List<DestinationConstant> _destinationConstants;
        private Dictionary<string, int> _schemaOrderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public XsltMapGenerator(
            ObservableCollection<FunctoidInstance> activeFunctoids,
            ObservableCollection<MappingConnection> connections,
            IEnumerable<PdfMarkedRegion>? markedRegions = null,
            IEnumerable<DestinationConstant>? destinationConstants = null) {
            _activeFunctoids = activeFunctoids ?? throw new ArgumentNullException(nameof(activeFunctoids));
            _connections = connections ?? throw new ArgumentNullException(nameof(connections));
            _instanceFallbackParameterCache = new Dictionary<Guid, Dictionary<int, string>>();
            _regionsById = (markedRegions ?? Enumerable.Empty<PdfMarkedRegion>())
                .Where(r => r != null)
                .ToDictionary(r => r.Id, r => r);
            _loopParentIds = _regionsById.Values
                .Where(r => r.IsLoop)
                .Select(r => r.Id)
                .Concat(_regionsById.Values.Where(r => r.ParentRegionId.HasValue).Select(r => r.ParentRegionId!.Value))
                .ToHashSet();
            _destinationConstants = (destinationConstants ?? Enumerable.Empty<DestinationConstant>())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.NodePath))
                .ToList();
        }

        public void GenerateAndSaveMap() {
            if (_connections.Count == 0 && _destinationConstants.Count == 0) {
                MessageBox.Show("The workspace canvas contains no connections or destination constants to compile.", "XSLT Engine Notice", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            try {
                _instanceFallbackParameterCache.Clear();
                string xsltOutput = CompileXsltPayload();
                string srcName = Path.GetFileName(MainForm.SourcePath);
                string destName = Path.GetFileName(MainForm.DestinationPath);
                string xsltFileName = (!string.IsNullOrWhiteSpace(srcName), !string.IsNullOrWhiteSpace(destName)) switch {
                    (true, true) => $"{srcName}_{destName}.xslt",
                    (true, false) => $"{srcName}_Map.xslt",
                    (false, true) => $"Map_{destName}.xslt",
                    _ => "CanvasMapExport.xslt"
                };
                string targetDir = Path.GetDirectoryName(MainForm.DestinationPath)
                    ?? Path.GetDirectoryName(MainForm.SourcePath)
                    ?? string.Empty;
                string xsltName = string.IsNullOrWhiteSpace(targetDir)
                    ? xsltFileName
                    : Path.Combine(targetDir, xsltFileName);
                // FIX: Use UTF8Encoding with false to omit the BOM header bytes
                File.WriteAllText(xsltName, xsltOutput,new UTF8Encoding(false));
                MainForm.XsltPath = xsltName;
                MainForm.LogSink?.Invoke($"Saved generated XSLT: {Path.GetFullPath(xsltName)}", "XSLT", nameof(GenerateAndSaveMap));
            } catch (Exception ex) {
                MessageBox.Show($"XSLT generation failed:\n{ex.Message}", "Pipeline Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Public helper to retrieve the raw compiled XSLT payload string for file bundling.
        /// </summary>
        public string CompileXsltPayloadPublic() {
            _instanceFallbackParameterCache.Clear();
            return CompileXsltPayload();
        }

        public object BuildDynamicExtensionObject() {
            var codeBuilder = new StringBuilder();
            codeBuilder.AppendLine("using System;");
            codeBuilder.AppendLine("using System.Linq;");
            codeBuilder.AppendLine("using System.Data;");
            codeBuilder.AppendLine("using System.Xml.XPath;");
            codeBuilder.AppendLine("using Microsoft.Data.SqlClient;");
            codeBuilder.AppendLine("using System.Globalization;");

            codeBuilder.AppendLine("namespace SkiaMapper.Dynamic {");
            codeBuilder.AppendLine("    public class FunctoidExtension {");
            codeBuilder.AppendLine("        public static Action<string, string, string>? LogCallback { get; set; }");
            codeBuilder.AppendLine("        public static void LogEmit(string message, string level = \"INFO\", string source = \"Functoid\") => LogCallback?.Invoke(message, level, source);");
            codeBuilder.AppendLine();

            var usedFunctoidIds = _connections
                .Where(c => c.Source != null && c.Source.Type == ConnectionEndpointType.Functoid && c.Source.FunctoidInstanceId.HasValue)
                .Select(c => c.Source.FunctoidInstanceId.Value)
                .Distinct()
                .ToList();

            var activeInstances = _activeFunctoids
                .Where(f => usedFunctoidIds.Contains(f.Id) || _connections.Any(c => c.Target?.FunctoidInstanceId == f.Id))
                .ToList();

            var addedSignatures = new HashSet<string>();

            foreach (var functoid in activeInstances) {
                int paramCount = _connections
                    .Where(c => c.Target?.Type == ConnectionEndpointType.Functoid && c.Target.FunctoidInstanceId == functoid.Id)
                    .Select(c => c.Target.InputIndex)
                    .DefaultIfEmpty(-1)
                    .Max() + 1;

                if (paramCount <= 0) {
                    paramCount = functoid.Definition?.InputParametersCount ?? 0;
                }

                string methodName = functoid.GetActualMethodName();

                string script;
                if (!string.IsNullOrWhiteSpace(functoid.CustomScriptBody)) {
                    script = WrapArrayFunctoidIfNeeded(functoid.CustomScriptBody.Trim(), methodName, paramCount);
                } else {
                    var paramList = string.Join(", ", Enumerable.Range(0, Math.Max(1, paramCount)).Select(i => $"object p{i}"));
                    script = $"public static string {methodName}({paramList}) {{ return p0?.ToString() ?? \"\"; }}";
                }

                if (!addedSignatures.Contains(script)) {
                    addedSignatures.Add(script);
                    codeBuilder.AppendLine(script);
                    codeBuilder.AppendLine();
                }
            }

            codeBuilder.AppendLine("    }");
            codeBuilder.AppendLine("}");

            SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(codeBuilder.ToString());

            var references = new MetadataReference[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Enumerable).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Data.DataRow).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(Microsoft.Data.SqlClient.SqlConnection).Assembly.Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.Runtime").Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.ComponentModel.Primitives").Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.ComponentModel.TypeConverter").Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.Xml.ReaderWriter").Location),
                MetadataReference.CreateFromFile(Assembly.Load("System.Private.Xml").Location),
                MetadataReference.CreateFromFile(typeof(System.Xml.XPath.XPathNodeIterator).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Text.RegularExpressions.Regex).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(System.Net.WebUtility).Assembly.Location)
            };

            var compilation = CSharpCompilation.Create(
                $"FunctoidAssembly_{Guid.NewGuid():N}",
                new[] { syntaxTree },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            using var ms = new MemoryStream();
            var emitResult = compilation.Emit(ms);

            if (!emitResult.Success) {
                var errors = emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.GetMessage());

                throw new InvalidOperationException($"Roslyn Functoid Compilation Failed:\n{string.Join("\n", errors)}");
            }

            ms.Seek(0, SeekOrigin.Begin);
            Assembly assembly = Assembly.Load(ms.ToArray());
            Type type = assembly.GetType("SkiaMapper.Dynamic.FunctoidExtension")!;
            var logProp = type.GetProperty("LogCallback", BindingFlags.Public | BindingFlags.Static);
            Action<string, string, string> forwardLog = (msg, level, source) => (LogSinkOverride ?? MainForm.LogSink)?.Invoke(msg, level, source);
            logProp?.SetValue(null, forwardLog);
            return Activator.CreateInstance(type)!;
        }

        internal Action<string, string, string>? LogSinkOverride { get; set; }


        private string CompileXsltPayload() {
            _schemaOrderMap = BuildDestinationSchemaOrderMap(MainForm.DestinationPath);
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");

            if (!string.IsNullOrWhiteSpace(MainForm.SourcePath)) {  // Embed Source and Destination paths into the XSLT header comments for re-hydration
                string safeSource = MainForm.SourcePath.Replace("--", "__");
                sb.AppendLine($"<!-- SourcePath: {safeSource} -->");
            }
            if (!string.IsNullOrWhiteSpace(MainForm.DestinationPath)) {
                string safeDest = MainForm.DestinationPath.Replace("--", "__");
                sb.AppendLine($"<!-- DestinationPath: {safeDest} -->");
            }

            sb.AppendLine("<xsl:stylesheet version=\"1.0\" ");
            sb.AppendLine("                xmlns:xsl=\"http://www.w3.org/1999/XSL/Transform\"");
            sb.AppendLine("                xmlns:user=\"urn:my-scripts\"");

            var discoveredPrefixes = new HashSet<string>();
            foreach (var conn in _connections) {
                AddValidPrefix(conn.Source?.NodePath, discoveredPrefixes);
                AddValidPrefix(conn.Target?.NodePath, discoveredPrefixes);
            }
            foreach (var dc in _destinationConstants) {
                AddValidPrefix(dc.NodePath, discoveredPrefixes);
            }

            foreach (var prefix in discoveredPrefixes) {
                sb.AppendLine($"                xmlns:{prefix}=\"http://tempuri.org/{prefix}\"");
            }

            sb.AppendLine("                exclude-result-prefixes=\"user\">");
            sb.AppendLine("  <xsl:output method=\"xml\" indent=\"yes\" encoding=\"utf-8\"/>");
            sb.AppendLine();

            sb.AppendLine("  <xsl:template match=\"/\">");

            var terminalConnections = _connections
                .Where(c => c.Target != null && c.Target.Type == ConnectionEndpointType.DestinationNode)
                .ToList();

            var rootNode = new XsltTreeNode { Name = "Root" };
            foreach (var connection in terminalConnections) {
                string path = connection.Target.NodePath;
                if (string.IsNullOrEmpty(path)) continue;

                string[] segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var currentNode = rootNode;
                XsltTreeNode? nearestLoopAncestor = null;
                XsltTreeNode? parentOfLeaf = null;
                foreach (var rawSegment in segments) {
                    string segment = rawSegment.Trim();
                    bool isAttr = segment.StartsWith("@");
                    if (!currentNode.Children.TryGetValue(segment, out var child)) {
                        child = new XsltTreeNode { Name = segment, IsAttribute = isAttr };
                        currentNode.Children[segment] = child;
                    }
                    parentOfLeaf = currentNode;
                    currentNode = child;
                    if (!isAttr && segment.Contains("Loop")) {
                        nearestLoopAncestor = currentNode;
                    }
                }

                string sourceExpr = TraceSourceEndpoint(connection.Source, out bool isFunctoidCall);
                if (isFunctoidCall && connection.Source?.Type == ConnectionEndpointType.Functoid && connection.Source.FunctoidInstanceId.HasValue) {
                    var srcFunctoid = _activeFunctoids.FirstOrDefault(f => f.Id == connection.Source.FunctoidInstanceId.Value);
                    string? srcScript = srcFunctoid?.CustomScriptBody ?? srcFunctoid?.Definition?.ScriptTemplate;
                    if (IsBoolReturnFunctoid(srcScript)) {
                        currentNode.ConditionExpression = sourceExpr;
                    } else {
                        currentNode.ValueExpression = sourceExpr;
                    }
                } else {
                    currentNode.ValueExpression = sourceExpr;
                }

                Guid? pdfLoopParentId = FindPdfLoopParentId(connection.Source);
                if (pdfLoopParentId.HasValue) {
                    string pdfLoopXPath = $"//PdfDocument/MarkedFields/Field[@Id='{pdfLoopParentId.Value}']/Row";
                    XsltTreeNode loopTargetNode = nearestLoopAncestor ?? (parentOfLeaf != null && parentOfLeaf != rootNode ? parentOfLeaf : currentNode);
                    if (string.IsNullOrEmpty(loopTargetNode.LoopSourcePath)) {
                        loopTargetNode.LoopSourcePath = pdfLoopXPath;
                    }
                } else if (string.IsNullOrEmpty(currentNode.ConditionExpression) &&
                           TryGetSourceLoopPath(connection.Source, out string rawLoopPath)) {
                    XsltTreeNode loopTargetNode = nearestLoopAncestor ?? currentNode;
                    if (string.IsNullOrEmpty(loopTargetNode.LoopSourcePath)) {
                        loopTargetNode.LoopSourcePath = rawLoopPath;
                    }
                }
            }

            foreach (var dc in _destinationConstants) {
                string[] segments = dc.NodePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var currentNode = rootNode;
                foreach (var rawSegment in segments) {
                    string segment = rawSegment.Trim();
                    bool isAttr = segment.StartsWith("@");
                    if (!currentNode.Children.TryGetValue(segment, out var child)) {
                        child = new XsltTreeNode { Name = segment, IsAttribute = isAttr };
                        currentNode.Children[segment] = child;
                    }
                    currentNode = child;
                }
                currentNode.IsConstant = true;
                currentNode.ConstantValue = dc.Value ?? string.Empty;
            }

            foreach (var child in OrderChildrenBySchema(rootNode.Children.Values, string.Empty, string.Empty)) {
                RenderNodeRecursive(child, sb, 2, null, string.Empty);
            }

            sb.AppendLine("  </xsl:template>");
            sb.AppendLine("</xsl:stylesheet>");

            return sb.ToString();
        }
        private void AddValidPrefix(string? nodePath, HashSet<string> prefixes) {
            if (string.IsNullOrEmpty(nodePath)) return;

            if (nodePath.StartsWith(PdfMarkedRegion.NodePathPrefix, StringComparison.OrdinalIgnoreCase)) {
                return;
            }

            // Ignore drive letters, absolute file paths, or PDF '@Text:' attribute displays
            if (nodePath.Contains(":\\") || nodePath.Contains(":/") || (nodePath.Length > 1 && nodePath[1] == ':') || nodePath.Contains("@Text:")) {
                return;
            }

            if (nodePath.Contains(':')) {
                string prefix = nodePath.Split(':')[0].Trim();
                if (prefix.Length > 0 && prefix.All(char.IsLetter)) {
                    prefixes.Add(prefix);
                }
            }
        }


        private bool TryGetSourceLoopPath(ConnectionEndpoint? source, out string rawPath) {
            rawPath = string.Empty;
            if (source == null) return false;

            if (source.Type == ConnectionEndpointType.SourceNode) {
                if (string.IsNullOrWhiteSpace(source.NodePath) ||
                    source.NodePath.StartsWith(PdfMarkedRegion.NodePathPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !source.NodePath.Contains("Loop", StringComparison.OrdinalIgnoreCase)) {
                    return false;
                }
                rawPath = $"//{ToValidXPath(source.NodePath)}";
            } else if (source.Type == ConnectionEndpointType.Functoid && source.FunctoidInstanceId.HasValue) {
                var srcFunctoid = _activeFunctoids.FirstOrDefault(f => f.Id == source.FunctoidInstanceId.Value);
                if (srcFunctoid != null && srcFunctoid.Definition?.Name == "Looping") {
                    rawPath = GetLoopingFunctoidRawPath(srcFunctoid.Id);
                } else {
                    var firstLoopInput = _connections.FirstOrDefault(c =>
                        c.Target?.FunctoidInstanceId == srcFunctoid?.Id &&
                        c.Source?.Type == ConnectionEndpointType.SourceNode &&
                        !string.IsNullOrWhiteSpace(c.Source.NodePath) &&
                        !c.Source.NodePath.StartsWith(PdfMarkedRegion.NodePathPrefix, StringComparison.OrdinalIgnoreCase) &&
                        c.Source.NodePath.Contains("Loop", StringComparison.OrdinalIgnoreCase));
                    if (firstLoopInput?.Source != null) {
                        string xp = ToValidXPath(firstLoopInput.Source.NodePath);
                        if (!string.IsNullOrWhiteSpace(xp)) {
                            rawPath = $"//{xp}";
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(rawPath) || rawPath == "//") {
                rawPath = string.Empty;
                return false;
            }

            int loopIndex = rawPath.LastIndexOf("Loop[@LoopId");
            if (loopIndex >= 0) {
                int closingBracket = rawPath.IndexOf(']', loopIndex);
                if (closingBracket > 0) {
                    rawPath = rawPath.Substring(0, closingBracket + 1);
                }
            }

            return true;
        }

        private string GetLoopingFunctoidRawPath(Guid functoidId) {
            var incomingWire = _connections.FirstOrDefault(c =>
                c.Target?.Type == ConnectionEndpointType.Functoid &&
                c.Target.FunctoidInstanceId == functoidId &&
                c.Target.InputIndex == 0);

            if (incomingWire?.Source != null) {
                if (incomingWire.Source.Type == ConnectionEndpointType.SourceNode && !string.IsNullOrEmpty(incomingWire.Source.NodePath)) {
                    return $"//{ToValidXPath(incomingWire.Source.NodePath)}";
                }
            }
            return string.Empty;
        }


        private void RenderNodeRecursive(XsltTreeNode node, StringBuilder sb, int indentLevel, string? activeLoopPath = null, string? parentSchemaPath = null) {
            string indent = new string(' ', indentLevel * 2);
            string currentSchemaPath = string.IsNullOrEmpty(parentSchemaPath)
                ? node.Name
                : $"{parentSchemaPath}/{node.Name}";

            bool hasLoop = !string.IsNullOrEmpty(node.LoopSourcePath);
            string currentLoopPath = hasLoop ? node.LoopSourcePath : activeLoopPath;

            if (node.IsAttribute) {
                string attrName = SanitizeXmlName(node.Name.TrimStart('@'));
                sb.AppendLine($"{indent}<xsl:attribute name=\"{attrName}\">");
                if (node.IsConstant) {
                    sb.AppendLine($"{indent}  <xsl:text>{EscapeXmlText(node.ConstantValue ?? string.Empty)}</xsl:text>");
                } else if (!string.IsNullOrEmpty(node.ValueExpression)) {
                    string expr = node.ValueExpression;
                    if (!string.IsNullOrEmpty(activeLoopPath) && activeLoopPath != "//") {
                        string prefix = activeLoopPath.TrimEnd('/') + "/";
                        if (prefix.Length > 1 && expr.Contains(prefix)) {
                            expr = expr.Replace(prefix, "");
                        }
                    }
                    sb.AppendLine($"{indent}  <xsl:value-of select=\"{expr}\" />");
                }
                sb.AppendLine($"{indent}</xsl:attribute>");
                return;
            }

            if (hasLoop) {
                sb.AppendLine($"{indent}<xsl:for-each select=\"{node.LoopSourcePath}\">");
                indentLevel++;
                indent = new string(' ', indentLevel * 2);
            }

            bool hasCondition = !string.IsNullOrEmpty(node.ConditionExpression);
            if (hasCondition) {
                string condExpr = node.ConditionExpression!;
                if (!string.IsNullOrEmpty(currentLoopPath) && currentLoopPath != "//") {
                    string prefix = currentLoopPath.TrimEnd('/') + "/";
                    if (prefix.Length > 1 && condExpr.Contains(prefix)) {
                        condExpr = condExpr.Replace(prefix, "");
                    }
                }
                sb.AppendLine($"{indent}<xsl:if test=\"{condExpr}\">");
                indentLevel++;
                indent = new string(' ', indentLevel * 2);
            }

            ParseLiteralElementName(node.Name, out string elemName, out string? loopIdAttr);
            string openAttrs = loopIdAttr != null
                ? $" LoopId=\"{System.Security.SecurityElement.Escape(loopIdAttr)}\""
                : string.Empty;

            var attributeChildren = OrderChildrenBySchema(
                node.Children.Values.Where(c => c.IsAttribute),
                currentSchemaPath,
                elemName);
            var elementChildren = OrderChildrenBySchema(
                node.Children.Values.Where(c => !c.IsAttribute),
                currentSchemaPath,
                elemName);

            if (elementChildren.Count == 0 && attributeChildren.Count == 0) {
                if (node.IsConstant) {
                    string rawConst = node.ConstantValue ?? string.Empty;
                    string escapedConst = EscapeXmlText(rawConst);
                    bool needsXslText = rawConst.Length > 0 && (char.IsWhiteSpace(rawConst[0]) || char.IsWhiteSpace(rawConst[^1]));
                    string innerContent = needsXslText ? $"<xsl:text>{escapedConst}</xsl:text>" : escapedConst;
                    sb.AppendLine($"{indent}<{elemName}{openAttrs}>{innerContent}</{elemName}>");
                } else if (!string.IsNullOrEmpty(node.ValueExpression)) {
                    string expr = node.ValueExpression;
                    if (!string.IsNullOrEmpty(currentLoopPath) && currentLoopPath != "//") {
                        string prefix = currentLoopPath.TrimEnd('/') + "/";
                        if (prefix.Length > 1 && expr.Contains(prefix)) {
                            expr = expr.Replace(prefix, "");
                        }
                    }

                    bool isFunctionCall = expr.Contains("(");
                    if (!isFunctionCall && expr.EndsWith("/Table", StringComparison.Ordinal)) {
                        sb.AppendLine($"{indent}<{elemName}{openAttrs}>");
                        sb.AppendLine($"{indent}  <xsl:copy-of select=\"{expr}\" />");
                        sb.AppendLine($"{indent}</{elemName}>");
                    } else {
                        string doeAttr = isFunctionCall ? " disable-output-escaping=\"yes\"" : "";
                        sb.AppendLine($"{indent}<{elemName}{openAttrs}>");
                        sb.AppendLine($"{indent}  <xsl:value-of select=\"{expr}\"{doeAttr} />");
                        sb.AppendLine($"{indent}</{elemName}>");
                    }
                } else {
                    sb.AppendLine($"{indent}<{elemName}{openAttrs}/>");
                }
            } else {
                sb.AppendLine($"{indent}<{elemName}{openAttrs}>");

                foreach (var attrChild in attributeChildren) {
                    RenderNodeRecursive(attrChild, sb, indentLevel + 1, currentLoopPath, currentSchemaPath);
                }

                if (node.IsConstant && elementChildren.Count == 0) {
                    sb.AppendLine($"{indent}  <xsl:text>{EscapeXmlText(node.ConstantValue ?? string.Empty)}</xsl:text>");
                }

                foreach (var elemChild in elementChildren) {
                    RenderNodeRecursive(elemChild, sb, indentLevel + 1, currentLoopPath, currentSchemaPath);
                }

                sb.AppendLine($"{indent}</{elemName}>");
            }

            if (hasCondition) {
                indentLevel--;
                indent = new string(' ', indentLevel * 2);
                sb.AppendLine($"{indent}</xsl:if>");
            }

            if (hasLoop) {
                indentLevel--;
                indent = new string(' ', indentLevel * 2);
                sb.AppendLine($"{indent}</xsl:for-each>");
            }
        }

        private List<XsltTreeNode> OrderChildrenBySchema(IEnumerable<XsltTreeNode> children, string parentSchemaPath, string parentElementName) {
            var indexed = children.Select((node, idx) => (node, idx)).ToList();
            if (indexed.Count <= 1) return indexed.Select(x => x.node).ToList();

            bool allNumberedSubElements = !string.IsNullOrEmpty(parentElementName) &&
                indexed.All(x =>
                    x.node.Name.StartsWith(parentElementName, StringComparison.OrdinalIgnoreCase) &&
                    x.node.Name.Length > parentElementName.Length &&
                    char.IsDigit(x.node.Name[parentElementName.Length]));

            return indexed
                .OrderBy(x => {
                    string fullKey = string.IsNullOrEmpty(parentSchemaPath)
                        ? x.node.Name
                        : $"{parentSchemaPath}/{x.node.Name}";
                    if (_schemaOrderMap.TryGetValue(fullKey, out int schemaIdx)) {
                        return (0, schemaIdx, string.Empty, x.idx);
                    }
                    if (allNumberedSubElements) {
                        return (1, 0, x.node.Name, x.idx);
                    }
                    return (2, 0, string.Empty, x.idx);
                })
                .Select(x => x.node)
                .ToList();
        }

        private static Dictionary<string, int> BuildDestinationSchemaOrderMap(string? destinationPath) {
            var orderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(destinationPath) || !File.Exists(destinationPath)) {
                return orderMap;
            }

            try {
                XDocument doc;
                try {
                    doc = XDocument.Load(destinationPath);
                } catch (System.Xml.XmlException xmlEx) when (xmlEx.Message.Contains("byte order mark", StringComparison.OrdinalIgnoreCase)) {
                    doc = XDocument.Parse(File.ReadAllText(destinationPath, Encoding.UTF8));
                }
                if (doc.Root == null) return orderMap;

                int seq = 0;
                void Walk(XElement elem, string parentPath, int occurrenceIndex, bool isRepeatedSibling) {
                    string segName = elem.Name.LocalName;
                    string? loopId = elem.Attribute("LoopId")?.Value?.Trim();
                    if (!string.IsNullOrEmpty(loopId)) {
                        segName = $"Loop [{loopId}]";
                    }
                    if (isRepeatedSibling) {
                        segName = $"{segName}[{occurrenceIndex}]";
                    }

                    string fullPath = string.IsNullOrEmpty(parentPath) ? segName : $"{parentPath}/{segName}";
                    orderMap.TryAdd(fullPath, seq++);

                    foreach (var attr in elem.Attributes()) {
                        string attrPath = $"{fullPath}/@{attr.Name.LocalName}";
                        orderMap.TryAdd(attrPath, seq++);
                    }

                    var children = elem.Elements().ToList();
                    var sigCounts = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var child in children) {
                        string? cLoopId = child.Attribute("LoopId")?.Value?.Trim();
                        string sig = string.IsNullOrEmpty(cLoopId) ? child.Name.LocalName : $"{child.Name.LocalName}_{cLoopId}";
                        sigCounts[sig] = sigCounts.TryGetValue(sig, out int c) ? c + 1 : 1;
                    }

                    var sigSeen = new Dictionary<string, int>(StringComparer.Ordinal);
                    foreach (var child in children) {
                        string? cLoopId = child.Attribute("LoopId")?.Value?.Trim();
                        string sig = string.IsNullOrEmpty(cLoopId) ? child.Name.LocalName : $"{child.Name.LocalName}_{cLoopId}";
                        int occ = sigSeen.TryGetValue(sig, out int s) ? s + 1 : 1;
                        sigSeen[sig] = occ;
                        Walk(child, fullPath, occ, sigCounts[sig] > 1);
                    }
                }

                Walk(doc.Root, string.Empty, 1, false);
            } catch {
                // Non-XML or unreadable destination schema falls back to numbered/insertion order.
            }

            return orderMap;
        }

        private static void ParseLiteralElementName(string rawName, out string elementName, out string? loopIdAttr) {
            loopIdAttr = null;
            string trimmed = (rawName ?? string.Empty).Trim();

            // Strip trailing 1-based occurrence index suffix like DTP[1] or Loop [2300][2],
            // but preserve numeric Loop [<id>] attributes like Loop [2300].
            if (trimmed.EndsWith("]", StringComparison.Ordinal)) {
                int lastOpen = trimmed.LastIndexOf('[');
                if (lastOpen > 0) {
                    string beforeLastBracket = trimmed.Substring(0, lastOpen).Trim();
                    string suffix = trimmed.Substring(lastOpen + 1, trimmed.Length - lastOpen - 2).Trim();
                    bool isLoopIdBracket = string.Equals(beforeLastBracket, "Loop", StringComparison.OrdinalIgnoreCase);
                    if (!isLoopIdBracket && int.TryParse(suffix, out _)) {
                        trimmed = beforeLastBracket;
                    }
                }
            }

            int openBracket = trimmed.IndexOf('[');
            int closeBracket = openBracket >= 0 ? trimmed.IndexOf(']', openBracket + 1) : -1;
            if (openBracket > 0 && closeBracket > openBracket) {
                string prefix = trimmed.Substring(0, openBracket).Trim();
                string inside = trimmed.Substring(openBracket + 1, closeBracket - openBracket - 1).Trim();
                elementName = SanitizeXmlName(prefix);
                if (!string.IsNullOrEmpty(inside)) {
                    loopIdAttr = inside;
                }
                return;
            }

            elementName = SanitizeXmlName(trimmed);
        }

        private static string SanitizeXmlName(string name) {
            if (string.IsNullOrWhiteSpace(name)) return "Node";
            var sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++) {
                char c = name[i];
                bool valid = i == 0
                    ? (char.IsLetter(c) || c == '_')
                    : (char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == ':');
                sb.Append(valid ? c : '_');
            }
            return sb.ToString();
        }
        private static string EscapeXmlText(string text) {
            return System.Security.SecurityElement.Escape(text) ?? string.Empty;
        }

        private class XsltTreeNode {
            public string Name { get; set; } = "";
            public bool IsAttribute { get; set; } = false;
            public Dictionary<string, XsltTreeNode> Children { get; } = new Dictionary<string, XsltTreeNode>();
            public string? ValueExpression { get; set; }
            public bool IsConstant { get; set; } = false;
            public string? ConstantValue { get; set; }
            public string? ConditionExpression { get; set; }
            public string? LoopSourcePath { get; set; }
        }

        private string TraceSourceEndpoint(ConnectionEndpoint source, out bool isFunctoidCall, string activeQualifier = null, HashSet<(Guid, int)>? visitedGroupChannels = null) {
            isFunctoidCall = false;
            if (source == null) return string.Empty;

            if (source.Type == ConnectionEndpointType.Group && source.GroupId.HasValue) {
                visitedGroupChannels ??= new HashSet<(Guid, int)>();
                var channelKey = (source.GroupId.Value, source.GroupChannelId);
                if (!visitedGroupChannels.Add(channelKey)) return string.Empty;

                var incoming = _connections.FirstOrDefault(c =>
                    c.Target != null &&
                    c.Target.Type == ConnectionEndpointType.Group &&
                    c.Target.GroupId == source.GroupId.Value &&
                    c.Target.GroupChannelId == source.GroupChannelId);

                if (incoming?.Source != null) {
                    return TraceSourceEndpoint(incoming.Source, out isFunctoidCall, activeQualifier, visitedGroupChannels);
                }

                return string.Empty;
            }

            if (source.Type == ConnectionEndpointType.Functoid && source.FunctoidInstanceId.HasValue) {
                isFunctoidCall = true;
                var targetFunctoid = _activeFunctoids.FirstOrDefault(f => f.Id == source.FunctoidInstanceId.Value);
                if (targetFunctoid == null) return "''";

                var inputConnections = _connections
                    .Where(c => c.Target != null &&
                                c.Target.Type == ConnectionEndpointType.Functoid &&
                                c.Target.FunctoidInstanceId == targetFunctoid.Id)
                    .ToList();

                // Automatically detect if a constant/qualifier is wired into this functoid
                string derivedQualifier = activeQualifier;
                if (string.IsNullOrEmpty(derivedQualifier)) {
                    derivedQualifier = DetectQualifierConstant(targetFunctoid.Id, inputConnections);
                }

                var argumentExpressions = new List<string>();
                int totalExpectedSlots = targetFunctoid.Definition?.InputParametersCount ?? 0;
                if (!string.IsNullOrWhiteSpace(targetFunctoid.CustomScriptBody) &&
                    !(targetFunctoid.Definition?.IsVariable ?? false)) {
                    var scriptConstraints = FunctoidAnalyzer.AnalyzeTemplate(targetFunctoid.CustomScriptBody);
                    if (!scriptConstraints.IsVariable) {
                        totalExpectedSlots = scriptConstraints.InitialSlots;
                    }
                }

                if (totalExpectedSlots == 0 && inputConnections.Count > 0) {
                    totalExpectedSlots = inputConnections.Max(c => c.Target.InputIndex) + 1;
                }

                for (int slotIndex = 0; slotIndex < totalExpectedSlots; slotIndex++) {
                    var matchingWire = inputConnections.FirstOrDefault(c => c.Target.InputIndex == slotIndex);

                    if (matchingWire != null && matchingWire.Source != null) {
                        if (matchingWire.Source.Type == ConnectionEndpointType.SourceNode) {
                            string cleanPath = ToValidXPath(matchingWire.Source.NodePath, derivedQualifier);
                            string? scriptBody = targetFunctoid.CustomScriptBody ?? targetFunctoid.Definition?.ScriptTemplate;
                            if (IsXPathNodeIteratorSlot(scriptBody, slotIndex)) {
                                argumentExpressions.Add($"//{cleanPath}");
                            } else {
                                argumentExpressions.Add($"string(//{cleanPath})");
                            }
                        } else if (matchingWire.Source.Type == ConnectionEndpointType.Functoid) {
                            string nestedCall = TraceSourceEndpoint(matchingWire.Source, out bool innerIsFunctoid, derivedQualifier, visitedGroupChannels);
                            argumentExpressions.Add(innerIsFunctoid || nestedCall.StartsWith("user:")
                                ? nestedCall
                                : $"string({nestedCall})");
                        } else if (matchingWire.Source.Type == ConnectionEndpointType.Group) {
                            string nestedCall = TraceSourceEndpoint(matchingWire.Source, out bool innerIsFunctoid, derivedQualifier, visitedGroupChannels);
                            if (!string.IsNullOrEmpty(nestedCall)) {
                                string? scriptBody = targetFunctoid.CustomScriptBody ?? targetFunctoid.Definition?.ScriptTemplate;
                                if (innerIsFunctoid || nestedCall.StartsWith("user:") || IsXPathNodeIteratorSlot(scriptBody, slotIndex)) {
                                    argumentExpressions.Add(nestedCall);
                                } else {
                                    argumentExpressions.Add($"string({nestedCall})");
                                }
                            } else {
                                argumentExpressions.Add("''");
                            }
                        }
                    } else {
                        if (_instanceFallbackParameterCache.TryGetValue(targetFunctoid.Id, out var customDefaults) &&
                            customDefaults.TryGetValue(slotIndex, out string? assignedDefaultLiteral)) {
                            argumentExpressions.Add(assignedDefaultLiteral);
                        } else if (targetFunctoid.CustomMethodName == "StringLeft" && slotIndex == 1) {
                            argumentExpressions.Add("5");
                        } else if (IsNumericParameterSlot(targetFunctoid.CustomScriptBody ?? targetFunctoid.Definition?.ScriptTemplate, slotIndex)) {
                            argumentExpressions.Add("0");
                        } else if (IsBoolParameterSlot(targetFunctoid.CustomScriptBody ?? targetFunctoid.Definition?.ScriptTemplate, slotIndex)) {
                            argumentExpressions.Add("false()");
                        } else if (IsXPathNodeIteratorSlot(targetFunctoid.CustomScriptBody ?? targetFunctoid.Definition?.ScriptTemplate, slotIndex)) {
                            argumentExpressions.Add("/..");
                        } else {
                            argumentExpressions.Add("''");
                        }
                    }
                }

                string joinedArgs = string.Join(", ", argumentExpressions);
                string methodName = targetFunctoid.GetActualMethodName();

                return $"user:{methodName}({joinedArgs})";
            }

            if (source.Type == ConnectionEndpointType.SourceNode && !string.IsNullOrEmpty(source.NodePath)) {
                string cleanPath = ToValidXPath(source.NodePath, activeQualifier);
                return $"//{cleanPath}";
            }

            return string.Empty;
        }

        /// <summary>
        /// Scans incoming functoid wires to detect if a String Constant or literal value representing a qualifier (e.g. ST, BY, VN) is attached.
        /// </summary>
        private string? DetectQualifierConstant(Guid functoidId, List<MappingConnection> inputConnections) {
            foreach (var conn in inputConnections) {
                if (conn.Source?.Type == ConnectionEndpointType.Functoid && conn.Source.FunctoidInstanceId.HasValue) {
                    var srcFunctoid = _activeFunctoids.FirstOrDefault(f => f.Id == conn.Source.FunctoidInstanceId.Value);
                    if (srcFunctoid != null && (srcFunctoid.Definition?.Name == "String Constant" || srcFunctoid.CustomMethodName != null)) {
                        string body = srcFunctoid.CustomScriptBody ?? "";
                        if (body.Contains("return")) {
                            int start = body.IndexOf('"');
                            int end = body.LastIndexOf('"');
                            if (start >= 0 && end > start) {
                                return body.Substring(start + 1, end - start - 1);
                            }
                        }
                        if (!string.IsNullOrEmpty(srcFunctoid.CustomMethodName) && srcFunctoid.CustomMethodName.Length <= 4) {
                            return srcFunctoid.CustomMethodName;
                        }
                    }
                }
            }
            return null;
        }

        private Guid? FindPdfLoopParentId(ConnectionEndpoint? source, HashSet<Guid>? visited = null, HashSet<(Guid, int)>? visitedGroupChannels = null) {
            if (source == null) return null;

            if (source.Type == ConnectionEndpointType.SourceNode &&
                PdfMarkedRegion.TryParseRegionId(source.NodePath, out Guid regionId) &&
                _regionsById.TryGetValue(regionId, out var region)) {
                if (region.ParentRegionId.HasValue) return region.ParentRegionId.Value;
                if (_loopParentIds.Contains(regionId)) return regionId;
                return null;
            }

            if (source.Type == ConnectionEndpointType.Functoid && source.FunctoidInstanceId.HasValue) {
                visited ??= new HashSet<Guid>();
                if (!visited.Add(source.FunctoidInstanceId.Value)) return null;

                var inputs = _connections.Where(c =>
                    c.Target?.Type == ConnectionEndpointType.Functoid &&
                    c.Target.FunctoidInstanceId == source.FunctoidInstanceId.Value);
                foreach (var input in inputs) {
                    var found = FindPdfLoopParentId(input.Source, visited, visitedGroupChannels);
                    if (found.HasValue) return found;
                }
            }

            if (source.Type == ConnectionEndpointType.Group && source.GroupId.HasValue) {
                visitedGroupChannels ??= new HashSet<(Guid, int)>();
                var channelKey = (source.GroupId.Value, source.GroupChannelId);
                if (!visitedGroupChannels.Add(channelKey)) return null;

                var incoming = _connections.FirstOrDefault(c =>
                    c.Target?.Type == ConnectionEndpointType.Group &&
                    c.Target.GroupId == source.GroupId.Value &&
                    c.Target.GroupChannelId == source.GroupChannelId);
                if (incoming?.Source != null) {
                    return FindPdfLoopParentId(incoming.Source, visited, visitedGroupChannels);
                }
            }

            return null;
        }

        private static string WrapArrayFunctoidIfNeeded(string scriptBody, string targetMethodName, int wiredParamCount) {
            try {
                var tree = CSharpSyntaxTree.ParseText($"class __FunctoidHost {{\n{scriptBody}\n}}");
                var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method == null) return scriptBody;

                string returnType = method.ReturnType.ToString().Trim();
                var parameters = method.ParameterList.Parameters;
                bool hasArrayReturn = returnType.EndsWith("[]", StringComparison.Ordinal);
                bool hasArrayParam = parameters.Any(p =>
                    p.Modifiers.Any(m => m.IsKind(SyntaxKind.ParamsKeyword)) ||
                    (p.Type?.ToString().Trim().EndsWith("[]", StringComparison.Ordinal) ?? false));

                if (!hasArrayReturn && !hasArrayParam) {
                    return scriptBody;
                }

                string implName = $"__impl_{method.Identifier.Text}_{Guid.NewGuid():N}";
                var implMethod = method
                    .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PrivateKeyword)))
                    .WithIdentifier(SyntaxFactory.Identifier(implName));

                var wrapperSb = new StringBuilder();
                wrapperSb.AppendLine(implMethod.NormalizeWhitespace().ToFullString());

                // Build XSLT-compatible scalar signature
                var wrapperParams = new List<string>();
                var callArgs = new List<string>();

                if (parameters.Count == 1 && hasArrayParam) {
                    string elemType = (parameters[0].Type?.ToString().Trim() ?? "string[]").TrimEnd('[', ']');
                    int count = Math.Max(1, wiredParamCount);
                    for (int i = 0; i < count; i++) {
                        wrapperParams.Add($"string p{i}");
                    }
                    if (elemType is "double" or "Double") {
                        var parsed = Enumerable.Range(0, count)
                            .Select(i => $"(double.TryParse(p{i}, out var d{i}) ? d{i} : 0d)");
                        callArgs.Add($"new double[] {{ {string.Join(", ", parsed)} }}");
                    } else if (elemType is "int" or "Int32") {
                        var parsed = Enumerable.Range(0, count)
                            .Select(i => $"(int.TryParse(p{i}, out var n{i}) ? n{i} : 0)");
                        callArgs.Add($"new int[] {{ {string.Join(", ", parsed)} }}");
                    } else if (count == 1) {
                        callArgs.Add("(p0 ?? string.Empty).Split(new[] { \"\\r\\n\", \"\\n\", \",\" }, StringSplitOptions.RemoveEmptyEntries)");
                    } else {
                        var items = Enumerable.Range(0, count).Select(i => $"p{i} ?? string.Empty");
                        callArgs.Add($"new string[] {{ {string.Join(", ", items)} }}");
                    }
                } else {
                    for (int i = 0; i < parameters.Count; i++) {
                        var p = parameters[i];
                        string pType = p.Type?.ToString().Trim() ?? "string";
                        string pName = p.Identifier.Text;
                        if (pType.EndsWith("[]", StringComparison.Ordinal)) {
                            string elemType = pType.TrimEnd('[', ']');
                            wrapperParams.Add($"string {pName}");
                            if (elemType is "double" or "Double") {
                                callArgs.Add($"({pName} ?? string.Empty).Split(new[] {{ ',', ';' }}, StringSplitOptions.RemoveEmptyEntries).Select(s => double.TryParse(s.Trim(), out var v) ? v : 0d).ToArray()");
                            } else {
                                callArgs.Add($"({pName} ?? string.Empty).Split(new[] {{ \"\\r\\n\", \"\\n\", \",\" }}, StringSplitOptions.RemoveEmptyEntries)");
                            }
                        } else {
                            wrapperParams.Add($"{pType} {pName}");
                            callArgs.Add(pName);
                        }
                    }
                }

                string wrapperReturn = hasArrayReturn ? "string" : returnType;
                string invocation = $"{implName}({string.Join(", ", callArgs)})";
                string returnStmt = hasArrayReturn
                    ? $"var __res = {invocation}; return __res == null ? string.Empty : string.Join(\"\\n\", __res);"
                    : $"return {invocation};";

                wrapperSb.AppendLine($"public {wrapperReturn} {targetMethodName}({string.Join(", ", wrapperParams)}) {{ {returnStmt} }}");
                return wrapperSb.ToString();
            } catch {
                return scriptBody;
            }
        }

        private static bool IsBoolReturnFunctoid(string? scriptBody) {
            if (string.IsNullOrWhiteSpace(scriptBody)) return false;
            try {
                var tree = CSharpSyntaxTree.ParseText($"class __FunctoidHost {{\n{scriptBody}\n}}");
                var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method == null) return false;
                string retType = method.ReturnType.ToString().Trim();
                return retType is "bool" or "Boolean" or "System.Boolean";
            } catch {
                return false;
            }
        }

        private static bool IsBoolParameterSlot(string? scriptBody, int slotIndex) {
            if (string.IsNullOrWhiteSpace(scriptBody) || slotIndex < 0) return false;
            try {
                var tree = CSharpSyntaxTree.ParseText($"class __FunctoidHost {{\n{scriptBody}\n}}");
                var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method == null || slotIndex >= method.ParameterList.Parameters.Count) return false;
                string typeName = method.ParameterList.Parameters[slotIndex].Type?.ToString().Trim() ?? string.Empty;
                return typeName is "bool" or "Boolean" or "System.Boolean";
            } catch {
                return false;
            }
        }

        private static bool IsXPathNodeIteratorSlot(string? scriptBody, int slotIndex) {
            if (string.IsNullOrWhiteSpace(scriptBody) || slotIndex < 0) return false;
            try {
                var tree = CSharpSyntaxTree.ParseText($"class __FunctoidHost {{\n{scriptBody}\n}}");
                var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method == null || slotIndex >= method.ParameterList.Parameters.Count) return false;
                string typeName = method.ParameterList.Parameters[slotIndex].Type?.ToString().Trim() ?? string.Empty;
                return typeName == "XPathNodeIterator" || typeName.EndsWith(".XPathNodeIterator", StringComparison.Ordinal);
            } catch {
                return false;
            }
        }

        private static bool IsNumericParameterSlot(string? scriptBody, int slotIndex) {
            if (string.IsNullOrWhiteSpace(scriptBody) || slotIndex < 0) return false;
            try {
                var tree = CSharpSyntaxTree.ParseText($"class __FunctoidHost {{\n{scriptBody}\n}}");
                var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (method == null || slotIndex >= method.ParameterList.Parameters.Count) return false;
                string typeName = method.ParameterList.Parameters[slotIndex].Type?.ToString().Trim().TrimEnd('?') ?? string.Empty;
                return typeName is "int" or "Int32" or "long" or "Int64" or "double" or "Double" or "float" or "Single" or "decimal" or "Decimal";
            } catch {
                return false;
            }
        }

        private string ToValidXPath(string rawPath, string? qualifier = null) {
            if (string.IsNullOrEmpty(rawPath)) return string.Empty;

            if (PdfMarkedRegion.TryParseRegionId(rawPath, out Guid regionId)) {
                if (_regionsById.TryGetValue(regionId, out var region)) {
                    if (region.ParentRegionId.HasValue) {
                        return $"PdfDocument/MarkedFields/Field[@Id='{region.ParentRegionId.Value}']/Row/Field[@Id='{regionId}']";
                    }
                    if (_loopParentIds.Contains(regionId)) {
                        return $"PdfDocument/MarkedFields/Field[@Id='{regionId}']/Row";
                    }
                    if (region.IsTable || (region.Name?.StartsWith("Table_", StringComparison.OrdinalIgnoreCase) ?? false)) {
                        return $"PdfDocument/MarkedFields/Field[@Id='{regionId}']/Table";
                    }
                }
                return $"PdfDocument/MarkedFields/Field[@Id='{regionId}']";
            }

            Clipboard.Clear();
            Clipboard.SetText($"rawPath:{rawPath} qualifier:{qualifier}");

            // Handle PDF content nodes formatted as '@Text: [value]' or spatial blocks
            if (rawPath.Contains("@Text:")) {
                int textIdx = rawPath.IndexOf("@Text:");
                if (textIdx >= 0) {
                    string basePath = rawPath.Substring(0, textIdx).TrimEnd('/', ' ');
                    string textValue = rawPath.Substring(textIdx + 6).Trim();

                    // Remove the filename prefix if present (e.g. "PO4.pdf/")
                    int slashIdx = basePath.IndexOf('/');
                    if (slashIdx >= 0 && basePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) == false) {
                        string firstSeg = basePath.Substring(0, slashIdx);
                        if (firstSeg.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) {
                            basePath = basePath.Substring(slashIdx + 1);
                        }
                    }

                    string escapedText = textValue.Replace("'", "&apos;");

                    var segments = basePath.Split('/');
                    var convertedSegments = new List<string>();
                    foreach (var seg in segments) {
                        string trimmed = seg.Trim();
                        if (string.IsNullOrEmpty(trimmed) || trimmed.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;

                        // Skip trailing "Block" segment since we append it explicitly below
                        if (trimmed.Equals("Block", StringComparison.OrdinalIgnoreCase)) continue;

                        if (trimmed.Equals("Document Content", StringComparison.OrdinalIgnoreCase)) {
                            convertedSegments.Add("DocumentContent");
                        } else if (trimmed.StartsWith("Page ")) {
                            string pageNum = trimmed.Substring(5);
                            convertedSegments.Add($"Page[@Number='{pageNum}']");
                        } else if (trimmed.Contains("Loop [")) {
                            // Extract LoopId safely from strings like "Loop [PO1] (Seq: 1)"
                            int startIdx = trimmed.IndexOf("[") + 1;
                            int endIdx = trimmed.IndexOf("]", startIdx);
                            if (startIdx > 0 && endIdx > startIdx) {
                                string loopId = trimmed.Substring(startIdx, endIdx - startIdx).Trim();
                                convertedSegments.Add($"Loop[@LoopId='{loopId}']");
                            } else {
                                convertedSegments.Add(trimmed.Replace(" ", "_"));
                            }
                        } else {
                            convertedSegments.Add(trimmed.Replace(" ", "_"));
                        }
                    }

                    string fullBasePath = string.Join("/", convertedSegments);

                    // Ensure root element 'PdfDocument' is included
                    if (!fullBasePath.StartsWith("PdfDocument", StringComparison.OrdinalIgnoreCase)) {
                        fullBasePath = "PdfDocument/" + fullBasePath;
                    }

                    string xpathExpr = $"{fullBasePath}/Block[Text='{escapedText}']/Text";

                    Clipboard.SetText($"xpath:{xpathExpr}");
                    return xpathExpr;
                }
            }

            // Standard path conversion logic for schema mapping tree
            string xpath = rawPath;
            var pathSegments = xpath.Split('/');
            for (int i = 0; i < pathSegments.Length; i++) {
                string seg = pathSegments[i].Trim();
                if (seg.Contains("Loop [")) {
                    int startIdx = seg.IndexOf("[") + 1;
                    int endIdx = seg.IndexOf("]", startIdx);
                    if (startIdx > 0 && endIdx > startIdx) {
                        string loopId = seg.Substring(startIdx, endIdx - startIdx).Trim();
                        pathSegments[i] = $"Loop[@LoopId='{loopId}']";
                    }
                } else if (seg.Contains(" [") && seg.EndsWith("]")) {
                    pathSegments[i] = seg.Replace(" [", "[@LoopId='").Replace("]", "']");
                } else if (seg.Equals("Document Content", StringComparison.OrdinalIgnoreCase)) {
                    pathSegments[i] = "DocumentContent";
                } else if (seg.StartsWith("Page ")) {
                    string pageNum = seg.Substring(5);
                    pathSegments[i] = $"Page[@Number='{pageNum}']";
                } else {
                    pathSegments[i] = seg.Replace(" ", "_");
                }
            }
            xpath = string.Join("/", pathSegments);

            if (!string.IsNullOrEmpty(qualifier) && xpath.Contains("Loop[@LoopId='N1']") && !xpath.Contains("N101=")) {
                xpath = xpath.Replace("Loop[@LoopId='N1']", $"Loop[@LoopId='N1'][N1/N101='{qualifier}']");
            }

            Clipboard.SetText($"xpath:{xpath!}");
            return xpath;
        }
        //509,514,524,529,530,532,535,553
    }
}