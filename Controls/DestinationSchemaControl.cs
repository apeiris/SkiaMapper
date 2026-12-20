using PdfiumViewer;
using SkiaMapper.Forms;
using SkiaMapper.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Xml;

namespace SkiaMapper.Controls;

public class DestinationSchemaControl : SKControl {
    #region Events & Callbacks
    public event EventHandler<string>? DestinationPathChanged;
    public event EventHandler? DestinationSchemaReloaded;
    public event EventHandler? DestinationSchemaEdited;
    public event EventHandler<string>? NodeClicked;
    public event EventHandler<string>? SetConstantRequested;
    public event EventHandler<string>? ClearMappingRequested;
    #endregion

    #region Fields & Properties
    private SchemaNode? _destinationRoot;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SchemaNode? DestinationRoot {
        get => _destinationRoot;
        set {
            _destinationRoot = value;
            ClearSearchHighlights();
            RebuildNodeYCache();
            Invalidate();
        }
    }

    private string _destinationPath = string.Empty;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string DestinationPath {
        get => _destinationPath;
        set {
            if (!string.Equals(_destinationPath, value, StringComparison.OrdinalIgnoreCase)) {
                _isDestinationModified = false;
                _pendingDestinationXml = null;
            }
            _destinationPath = value;
            UpdateDestinationWatcher();
            Invalidate();
        }
    }

    private bool _isDestinationModified = false;
    private string? _pendingDestinationXml = null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsDestinationModified => _isDestinationModified;

    private float destinationVirtualScrollY = 0f;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public float VirtualScrollY {
        get => destinationVirtualScrollY;
        set {
            destinationVirtualScrollY = Math.Min(0f, value);
            Invalidate();
        }
    }
    private float maxDestinationContentHeight = 0f;
    private bool isDraggingDestinationScrollbar = false;
    private float scrollbarDragStartY = 0f;
    private float scrollbarDragStartScrollY = 0f;

    private readonly Dictionary<string, float> _destinationNodeYCache = [];
    private readonly Dictionary<string, string> _nodeConstants = new(StringComparer.Ordinal);
    private readonly HashSet<string> _connectedNodePaths = new(StringComparer.Ordinal);

    private SKRect destinationFileEllipsisRect;
    private SKRect destinationFileViewRect;
    private SKRect destinationFileEditRect;
    private SKRect destinationFindRect;
    private SKRect destinationHelpRect;
    private SKRect destinationCollapseRect;
    private const float HeaderHeight = 32f;

    private readonly HashSet<string> _searchMatches = new(StringComparer.Ordinal);
    private List<string> _orderedSearchMatches = new();
    private string? _activeSearchMatchPath;
    private int _activeSearchIndex = -1;
    private string _lastSearchQuery = string.Empty;
    private SchemaFindDialog? _findDialog;

    private readonly SKFont _headerButtonFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 12f);
    private readonly SKFont _headerTitleFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 11f);
    private SKTypeface? iconTypeface;
    private ContextMenuStrip? _nodeContextMenu;
    private string? _contextTargetNodePath;
    private FileSystemWatcher? _destinationWatcher;
    private DateTime _lastLoadedWriteTimeUtc = DateTime.MinValue;
    private bool _suppressWatcherReload = false;
    #endregion

    public DestinationSchemaControl() {
        this.DoubleBuffered = true;
        this.Dock = DockStyle.Fill;
        this.SetStyle(ControlStyles.Selectable, true);
        this.MouseWheel += DestinationSchemaControl_MouseWheel;

        try {
            var assembly = Assembly.GetExecutingAssembly();
            string resourceName = "SkiaMapper.MaterialIcons-Regular.ttf";
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null) {
                iconTypeface = SKTypeface.FromStream(stream);
            }
        } catch { }

        InitializeNodeContextMenu();
    }

    private void UpdateDestinationWatcher() {
        _destinationWatcher?.Dispose();
        _destinationWatcher = null;
        _lastLoadedWriteTimeUtc = DateTime.MinValue;

        if (string.IsNullOrWhiteSpace(_destinationPath) || !File.Exists(_destinationPath)) return;

        try {
            _lastLoadedWriteTimeUtc = File.GetLastWriteTimeUtc(_destinationPath);
            string? dir = Path.GetDirectoryName(_destinationPath);
            string fileName = Path.GetFileName(_destinationPath);
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName)) return;

            _destinationWatcher = new FileSystemWatcher(dir, fileName) {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            _destinationWatcher.Changed += OnWatchedDestinationFileChanged;
            _destinationWatcher.Created += OnWatchedDestinationFileChanged;
            _destinationWatcher.Renamed += OnWatchedDestinationFileChanged;
        } catch {
            // Non-fatal if filesystem watcher cannot be attached
        }
    }

    private void OnWatchedDestinationFileChanged(object sender, FileSystemEventArgs e) {
        if (_suppressWatcherReload || IsDisposed || !IsHandleCreated) return;
        try {
            BeginInvoke(new Action(() => {
                if (IsDisposed || string.IsNullOrWhiteSpace(_destinationPath) || !File.Exists(_destinationPath)) return;
                DateTime writeTime = File.GetLastWriteTimeUtc(_destinationPath);
                if (writeTime <= _lastLoadedWriteTimeUtc) return;
                ReloadEditedDestinationSchema(_destinationPath);
            }));
        } catch { }
    }

    internal bool ReloadEditedDestinationSchema(string filePath) {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        try {
            SchemaNode? reloadedRoot = MainForm.LoadSchemaFromFile(filePath);
            if (reloadedRoot == null) return false;

            _destinationRoot = reloadedRoot;
            _lastLoadedWriteTimeUtc = File.GetLastWriteTimeUtc(filePath);
            ClearSearchHighlights();
            RebuildNodeYCache();
            DestinationSchemaEdited?.Invoke(this, EventArgs.Empty);
            Invalidate();
            this.Parent?.Invalidate();
            return true;
        } catch (Exception ex) {
            MessageBox.Show($"Failed to reload edited schema:\n{ex.Message}", "Schema Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private void InitializeNodeContextMenu() {
        _nodeContextMenu = new ContextMenuStrip();

        var setConstantItem = new ToolStripMenuItem("Set Constant Value...");
        setConstantItem.Click += (s, e) => {
            if (!string.IsNullOrEmpty(_contextTargetNodePath)) {
                SetConstantRequested?.Invoke(this, _contextTargetNodePath);
            }
        };

        var clearMappingItem = new ToolStripMenuItem("Clear Mapping");
        clearMappingItem.Click += (s, e) => {
            if (!string.IsNullOrEmpty(_contextTargetNodePath)) {
                ClearMappingRequested?.Invoke(this, _contextTargetNodePath);
            }
        };

        _nodeContextMenu.Items.Add(setConstantItem);
        _nodeContextMenu.Items.Add(new ToolStripSeparator());
        _nodeContextMenu.Items.Add(clearMappingItem);
    }

    public string? GetNodeConstant(string nodePath) {
        if (string.IsNullOrEmpty(nodePath)) return null;
        return _nodeConstants.TryGetValue(nodePath, out var value) ? value : null;
    }

    public void SetNodeConstant(string nodePath, string? value) {
        if (string.IsNullOrEmpty(nodePath)) return;
        if (value == null) {
            if (_nodeConstants.Remove(nodePath)) {
                Invalidate();
            }
        } else {
            _nodeConstants[nodePath] = value;
            Invalidate();
        }
    }

    public List<DestinationConstant> GetAllConstants() {
        return _nodeConstants
            .Select(kvp => new DestinationConstant { NodePath = kvp.Key, Value = kvp.Value })
            .ToList();
    }

    public void SetConstants(IEnumerable<DestinationConstant>? constants) {
        _nodeConstants.Clear();
        if (constants != null) {
            foreach (var c in constants) {
                if (!string.IsNullOrEmpty(c.NodePath)) {
                    _nodeConstants[c.NodePath] = c.Value ?? string.Empty;
                }
            }
        }
        Invalidate();
    }

    public void ClearAllConstants() {
        if (_nodeConstants.Count > 0) {
            _nodeConstants.Clear();
            Invalidate();
        }
    }

    public void PruneConstantsNotIn(IReadOnlySet<string> validNodePaths) {
        if (_nodeConstants.Count == 0) return;
        var staleKeys = _nodeConstants.Keys.Where(k => !validNodePaths.Contains(k)).ToList();
        if (staleKeys.Count > 0) {
            foreach (var key in staleKeys) {
                _nodeConstants.Remove(key);
            }
            Invalidate();
        }
    }

    public void SetConnectedNodePaths(IEnumerable<string>? connectedPaths) {
        _connectedNodePaths.Clear();
        if (connectedPaths != null) {
            foreach (var path in connectedPaths) {
                if (!string.IsNullOrWhiteSpace(path)) {
                    _connectedNodePaths.Add(path);
                }
            }
        }
        Invalidate();
    }

    public void UpdateDestinationXmlConstant(string nodePath, string? value) {
        string activeDestPath = !string.IsNullOrWhiteSpace(_destinationPath) ? _destinationPath : MainForm.DestinationPath;
        if (string.IsNullOrWhiteSpace(activeDestPath) || !File.Exists(activeDestPath)) return;
        if (string.IsNullOrWhiteSpace(nodePath)) return;

        try {
            XmlDocument doc;
            if (!string.IsNullOrEmpty(_pendingDestinationXml)) {
                doc = new XmlDocument { PreserveWhitespace = true };
                doc.LoadXml(_pendingDestinationXml);
            } else {
                doc = MainForm.LoadXmlDocumentWithFallback(activeDestPath, preserveWhitespace: true);
            }
            if (doc.DocumentElement == null) return;

            // Do not mutate W3C XSD schema definitions directly
            if (doc.DocumentElement.LocalName == "schema" ||
                doc.DocumentElement.NamespaceURI == "http://www.w3.org/2001/XMLSchema") {
                return;
            }

            string[] segments = nodePath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || !XmlElementMatchesSegment(doc.DocumentElement, segments[0].Trim())) {
                return;
            }

            var targetElements = new List<XmlElement>();
            bool isAttributeTarget = segments[^1].Trim().StartsWith("@", StringComparison.Ordinal);
            int lastElementIndex = isAttributeTarget ? segments.Length - 2 : segments.Length - 1;
            CollectMatchingElements(doc.DocumentElement, segments, 1, lastElementIndex, targetElements);

            if (targetElements.Count == 0) return;

            string newValue = value ?? string.Empty;
            if (isAttributeTarget) {
                string attrName = segments[^1].Trim().Substring(1);
                foreach (var elem in targetElements) {
                    elem.SetAttribute(attrName, newValue);
                }
            } else {
                foreach (var elem in targetElements) {
                    bool hasChildElements = elem.ChildNodes.OfType<XmlElement>().Any();
                    if (!hasChildElements) {
                        elem.InnerText = newValue;
                    }
                }
            }

            using var sw = new Utf8StringWriter();
            doc.Save(sw);
            _pendingDestinationXml = sw.ToString();
            _isDestinationModified = true;
            Invalidate();
            MainForm.LogSink?.Invoke($"Modified destination XML constant at {nodePath} (unsaved)", "INFO", nameof(UpdateDestinationXmlConstant));
        } catch (Exception ex) {
            MainForm.LogSink?.Invoke($"Failed to update destination XML for {nodePath}: {ex.Message}", "ERROR", nameof(UpdateDestinationXmlConstant));
        }
    }

    public bool SaveDestinationDocument() {
        if (!_isDestinationModified || string.IsNullOrEmpty(_pendingDestinationXml)) {
            return true;
        }

        string activeDestPath = !string.IsNullOrWhiteSpace(_destinationPath) ? _destinationPath : MainForm.DestinationPath;
        if (string.IsNullOrWhiteSpace(activeDestPath)) {
            using var sfd = new SaveFileDialog {
                Filter = "XML Files (*.xml)|*.xml|All Files (*.*)|*.*",
                Title = "Save Destination Document"
            };
            if (sfd.ShowDialog(this.FindForm()) != DialogResult.OK) {
                return false;
            }
            activeDestPath = sfd.FileName;
            _destinationPath = activeDestPath;
            DestinationPathChanged?.Invoke(this, activeDestPath);
        }

        try {
            File.WriteAllText(activeDestPath, _pendingDestinationXml, new System.Text.UTF8Encoding(false));
            _isDestinationModified = false;
            _pendingDestinationXml = null;
            Invalidate();
            MainForm.LogSink?.Invoke($"Saved destination document: {activeDestPath}", "INFO", nameof(SaveDestinationDocument));
            return true;
        } catch (Exception ex) {
            MessageBox.Show($"Failed to save destination document:\n{ex.Message}", "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    private static void CollectMatchingElements(XmlElement current, string[] segments, int nextSegmentIndex, int lastElementIndex, List<XmlElement> results) {
        if (nextSegmentIndex > lastElementIndex) {
            results.Add(current);
            return;
        }

        string segment = segments[nextSegmentIndex].Trim();
        int? occurrenceIndex = null;
        if (segment.EndsWith("]", StringComparison.Ordinal)) {
            int lastOpen = segment.LastIndexOf('[');
            if (lastOpen > 0) {
                string suffix = segment.Substring(lastOpen + 1, segment.Length - lastOpen - 2).Trim();
                if (int.TryParse(suffix, out int parsedIdx) && parsedIdx >= 1) {
                    occurrenceIndex = parsedIdx;
                    segment = segment.Substring(0, lastOpen).Trim();
                }
            }
        }

        var matchingChildren = current.ChildNodes
            .OfType<XmlElement>()
            .Where(child => XmlElementMatchesSegment(child, segment))
            .ToList();

        if (occurrenceIndex.HasValue) {
            int zeroBased = occurrenceIndex.Value - 1;
            if (zeroBased >= 0 && zeroBased < matchingChildren.Count) {
                CollectMatchingElements(matchingChildren[zeroBased], segments, nextSegmentIndex + 1, lastElementIndex, results);
            }
            return;
        }

        foreach (var child in matchingChildren) {
            CollectMatchingElements(child, segments, nextSegmentIndex + 1, lastElementIndex, results);
        }
    }

    private static bool XmlElementMatchesSegment(XmlElement element, string segment) {
        string loopId = element.GetAttribute("LoopId");
        string displayName = !string.IsNullOrEmpty(loopId) ? $"Loop [{loopId}]" : element.Name;
        return string.Equals(displayName, segment, StringComparison.Ordinal) ||
               string.Equals(element.Name, segment, StringComparison.Ordinal);
    }

    private void RebuildNodeYCache() {
        maxDestinationContentHeight = SkiaMapperControl.PopulateNodeYCache(_destinationRoot, _destinationNodeYCache);
    }

    public float? GetNodeWorkspaceY(string nodePath) {
        if (string.IsNullOrEmpty(nodePath)) return null;
        if (_destinationNodeYCache.Count == 0 && _destinationRoot != null) {
            RebuildNodeYCache();
        }
        if (_destinationNodeYCache.TryGetValue(nodePath, out float contentY)) {
            return HeaderHeight + 8f + destinationVirtualScrollY + contentY;
        }
        return null;
    }

    public string? HitTestNodePath(float localY) {
        float contentMouseY = localY - (HeaderHeight + 8f + destinationVirtualScrollY);
        string foundPath = string.Empty;
        if (_destinationRoot != null && SkiaMapperControl.FindNodePathAtPosition(_destinationRoot, contentMouseY, "", ref foundPath)) {
            return foundPath;
        }
        return null;
    }

    private void DestinationSchemaControl_MouseWheel(object? sender, MouseEventArgs e) {
        float viewableHeight = Height - HeaderHeight;
        if (maxDestinationContentHeight <= viewableHeight) {
            destinationVirtualScrollY = 0f;
            Invalidate();
            return;
        }

        int scrollDelta = e.Delta > 0 ? 30 : -30;
        destinationVirtualScrollY += scrollDelta;
        float minScrollY = -(maxDestinationContentHeight - viewableHeight);
        destinationVirtualScrollY = Math.Clamp(destinationVirtualScrollY, minScrollY, 0f);

        Invalidate();
        this.Parent?.Invalidate();
    }

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e) {
        base.OnPaintSurface(e);
        _destinationNodeYCache.Clear();

        var canvas = e.Surface.Canvas;
        int w = e.Info.Width;
        int h = e.Info.Height;
        canvas.Clear(SKColors.GhostWhite);

        SKRect rightHeaderRect = new SKRect(0, 0, w, HeaderHeight);
        using (var headerBg = new SKPaint { Color = new SKColor(230, 235, 242), Style = SKPaintStyle.Fill, IsAntialias = true }) {
            canvas.DrawRect(rightHeaderRect, headerBg);
        }
        using (var headerBorder = new SKPaint { Color = new SKColor(180, 190, 205), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true }) {
            canvas.DrawLine(0, HeaderHeight, w, HeaderHeight, headerBorder);
        }

        float btnWidth = 24f;
        float btnHeight = 20f;
        destinationFileEllipsisRect = new SKRect(w - btnWidth - 6f, (HeaderHeight - btnHeight) / 2f, w - 6f, (HeaderHeight + btnHeight) / 2f);
        destinationFileViewRect = new SKRect(destinationFileEllipsisRect.Left - btnWidth - 4f, destinationFileEllipsisRect.Top, destinationFileEllipsisRect.Left - 4f, destinationFileEllipsisRect.Bottom);
        destinationFileEditRect = new SKRect(destinationFileViewRect.Left - btnWidth - 4f, destinationFileViewRect.Top, destinationFileViewRect.Left - 4f, destinationFileViewRect.Bottom);
        bool showCollapseTree = _destinationRoot != null;
        destinationFindRect = new SKRect(destinationFileEditRect.Left - btnWidth - 4f, destinationFileEditRect.Top, destinationFileEditRect.Left - 4f, destinationFileEditRect.Bottom);
        destinationHelpRect = new SKRect(destinationFindRect.Left - btnWidth - 4f, destinationFindRect.Top, destinationFindRect.Left - 4f, destinationFindRect.Bottom);
        destinationCollapseRect = showCollapseTree
            ? new SKRect(destinationHelpRect.Left - btnWidth - 4f, destinationHelpRect.Top, destinationHelpRect.Left - 4f, destinationHelpRect.Bottom)
            : SKRect.Empty;

        using (var btnBg = new SKPaint { Color = new SKColor(210, 220, 235), Style = SKPaintStyle.Fill, IsAntialias = true })
        using (var btnBorder = new SKPaint { Color = new SKColor(160, 175, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true })
        using (var btnTextPaint = new SKPaint { Color = new SKColor(40, 50, 70), IsAntialias = true })
        using (var iconStroke = new SKPaint { Color = new SKColor(40, 50, 70), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true })
        using (var iconFill = new SKPaint { Color = new SKColor(40, 50, 70), Style = SKPaintStyle.Fill, IsAntialias = true }) {

            canvas.DrawRoundRect(destinationFileEllipsisRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(destinationFileEllipsisRect, 3f, 3f, btnBorder);
            canvas.DrawText("...", destinationFileEllipsisRect.MidX, destinationFileEllipsisRect.MidY + 4f, SKTextAlign.Center, _headerButtonFont, btnTextPaint);

            canvas.DrawRoundRect(destinationFileViewRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(destinationFileViewRect, 3f, 3f, btnBorder);
            float cx = destinationFileViewRect.MidX, cy = destinationFileViewRect.MidY;
            using (var eyePath = new SKPath()) {
                eyePath.MoveTo(cx - 7f, cy);
                eyePath.QuadTo(cx, cy - 6f, cx + 7f, cy);
                eyePath.QuadTo(cx, cy + 6f, cx - 7f, cy);
                canvas.DrawPath(eyePath, iconStroke);
            }
            canvas.DrawCircle(cx, cy, 2f, iconFill);

            canvas.DrawRoundRect(destinationFileEditRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(destinationFileEditRect, 3f, 3f, btnBorder);
            if (iconTypeface != null) {
                using var iconFont = new SKFont(iconTypeface, 12f);
                canvas.DrawText("\uE3C9", destinationFileEditRect.MidX, destinationFileEditRect.MidY + 4f, SKTextAlign.Center, iconFont, btnTextPaint);
            }

            if (_searchMatches.Count > 0) {
                using var activeFindBg = new SKPaint { Color = new SKColor(254, 243, 199), Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRoundRect(destinationFindRect, 3f, 3f, activeFindBg);
            } else {
                canvas.DrawRoundRect(destinationFindRect, 3f, 3f, btnBg);
            }
            canvas.DrawRoundRect(destinationFindRect, 3f, 3f, btnBorder);
            SchemaFindDialog.DrawFindIcon(canvas, destinationFindRect, iconStroke);

            HelpNotePopup.DrawHelpButton(canvas, destinationHelpRect, btnBg, btnBorder, _headerButtonFont, btnTextPaint);

            if (showCollapseTree) {
                canvas.DrawRoundRect(destinationCollapseRect, 3f, 3f, btnBg);
                canvas.DrawRoundRect(destinationCollapseRect, 3f, 3f, btnBorder);
                SkiaMapperControl.DrawCollapseTreeIcon(canvas, destinationCollapseRect, iconStroke, SkiaMapperControl.IsTreeCollapsed(_destinationRoot));
            }
        }

        float labelRightEdge = showCollapseTree ? destinationCollapseRect.Left - 4f : destinationHelpRect.Left - 4f;
        SKRect labelClipRect = new SKRect(0, 0, labelRightEdge, HeaderHeight);
        string activeDestPath = !string.IsNullOrWhiteSpace(_destinationPath) ? _destinationPath : MainForm.DestinationPath;
        string baseLabelText = !string.IsNullOrWhiteSpace(activeDestPath)
            ? $"Destination Document: {Path.GetFileName(activeDestPath)}"
            : "Destination Document";
        string destLabelText = _isDestinationModified ? $"{baseLabelText} *" : baseLabelText;

        canvas.Save();
        canvas.ClipRect(labelClipRect);
        float labelX = 12f;
        if (_isDestinationModified) {
            using var dirtyDotPaint = new SKPaint { Color = new SKColor(231, 76, 60), Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawCircle(10f, HeaderHeight / 2f, 3.5f, dirtyDotPaint);
            labelX = 18f;
        }
        using (var headerTextPaint = new SKPaint { Color = new SKColor(50, 65, 85), IsAntialias = true }) {
            canvas.DrawText(destLabelText, labelX, 21f, _headerTitleFont, headerTextPaint);
        }
        canvas.Restore();

        SKRect clipArea = new SKRect(0, HeaderHeight, w, h);
        canvas.Save();
        canvas.ClipRect(clipArea);

        float currentY = 0f;
        if (_destinationRoot != null) {
            maxDestinationContentHeight = RenderTreeElement(canvas, _destinationRoot, 15f, ref currentY, 0, "");
        }
        canvas.Restore();

        float viewableHeight = h - HeaderHeight;
        if (maxDestinationContentHeight > viewableHeight) {
            float scrollbarWidth = 5f;
            float trackLeft = w - scrollbarWidth - 4f;
            float trackTop = HeaderHeight + 4f;
            float trackHeight = viewableHeight - 8f;

            float viewRatio = trackHeight / maxDestinationContentHeight;
            float thumbHeight = Math.Max(25f, trackHeight * viewRatio);
            float scrollMaxVirtual = maxDestinationContentHeight - trackHeight;
            float scrollPercent = scrollMaxVirtual <= 0 ? 0 : (-destinationVirtualScrollY / scrollMaxVirtual);
            float thumbTop = trackTop + ((trackHeight - thumbHeight) * scrollPercent);

            using var trackPaint = new SKPaint { Color = new SKColor(220, 225, 235, 120), Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(trackLeft, trackTop, trackLeft + scrollbarWidth, trackTop + trackHeight), 2.5f, 2.5f, trackPaint);

            using var thumbPaint = new SKPaint { Color = new SKColor(150, 165, 180, 200), Style = SKPaintStyle.Fill, IsAntialias = true };
            canvas.DrawRoundRect(new SKRect(trackLeft, thumbTop, trackLeft + scrollbarWidth, thumbTop + thumbHeight), 2.5f, 2.5f, thumbPaint);
        }
    }

    private float RenderTreeElement(SKCanvas canvas, SchemaNode node, float currentX, ref float currentY, int currentDepth = 0, string parentPath = "") {
        using var font = new SKFont(SKTypeface.Default, 12f);
        using var textPaint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var nodeBoxPaint = new SKPaint { Color = new SKColor(220, 230, 242), Style = SKPaintStyle.Fill };
        using var nodeBorderPaint = new SKPaint { Color = new SKColor(120, 150, 180), Style = SKPaintStyle.Stroke, StrokeWidth = 1f };

        float nodeHeight = 22f;
        float indentSpacing = 15f;
        float totalBranchHeight = nodeHeight + 4f;

        string currentPath = string.IsNullOrEmpty(parentPath) ? node.Name : $"{parentPath}/{node.Name}";
        bool hasConstant = _nodeConstants.TryGetValue(currentPath, out string? constantValue);
        bool isConnected = _connectedNodePaths.Contains(currentPath);
        bool isSearchMatch = _searchMatches.Contains(currentPath);
        bool isActiveMatch = string.Equals(_activeSearchMatchPath, currentPath, StringComparison.Ordinal);
        if (isActiveMatch) {
            nodeBoxPaint.Color = new SKColor(254, 240, 138);
            nodeBorderPaint.Color = new SKColor(234, 88, 12);
            nodeBorderPaint.StrokeWidth = 2f;
        } else if (isSearchMatch) {
            nodeBoxPaint.Color = new SKColor(254, 249, 195);
            nodeBorderPaint.Color = new SKColor(234, 179, 8);
        } else if (isConnected) {
            nodeBoxPaint.Color = new SKColor(224, 247, 233);
            nodeBorderPaint.Color = new SKColor(46, 204, 113);
        } else if (hasConstant) {
            nodeBoxPaint.Color = new SKColor(255, 250, 235);
            nodeBorderPaint.Color = new SKColor(217, 155, 38);
        }

        float contentCenterY = currentY + (nodeHeight / 2f);
        node.LastRenderedY = contentCenterY;
        node.LastRenderedHeight = nodeHeight;
        _destinationNodeYCache[currentPath] = contentCenterY;

        float screenRowTop = HeaderHeight + 8f + destinationVirtualScrollY + currentY;
        SKRect rowRect = new SKRect(4f, screenRowTop, Width - 12f, screenRowTop + nodeHeight);

        canvas.Save();
        canvas.ClipRect(rowRect);
        canvas.DrawRoundRect(rowRect, 2f, 2f, nodeBoxPaint);
        canvas.DrawRoundRect(rowRect, 2f, 2f, nodeBorderPaint);

        if (isConnected) {
            using var accentPaint = new SKPaint { Color = new SKColor(46, 204, 113), Style = SKPaintStyle.Fill };
            canvas.DrawRect(new SKRect(rowRect.Left, rowRect.Top, rowRect.Left + 3.5f, rowRect.Bottom), accentPaint);
        } else if (hasConstant) {
            using var accentPaint = new SKPaint { Color = new SKColor(217, 119, 6), Style = SKPaintStyle.Fill };
            canvas.DrawRect(new SKRect(rowRect.Left, rowRect.Top, rowRect.Left + 3.5f, rowRect.Bottom), accentPaint);
        }

        string expandGlyph = node.Children.Count > 0 ? (node.IsExpanded ? "▼ " : "► ") : "  ";
        float textStartX = 4f + 6f + (currentDepth * indentSpacing);
        string labelText = $"{expandGlyph}{node.Name}";
        canvas.DrawText(labelText, textStartX, screenRowTop + 16f, font, textPaint);

        if (hasConstant) {
            string rawPreview = (constantValue ?? string.Empty).Replace("\r", " ").Replace("\n", " ");
            if (rawPreview.Length > 24) {
                rawPreview = rawPreview.Substring(0, 23) + "…";
            }
            string badgeText = $"= \"{rawPreview}\"";
            float nameWidth = font.MeasureText(labelText);
            using var badgeFont = new SKFont(SKTypeface.Default, 11f);
            float badgeTextWidth = badgeFont.MeasureText(badgeText);
            float badgeLeft = textStartX + nameWidth + 8f;
            float maxBadgeRight = rowRect.Right - 4f;
            if (badgeLeft + 14f < maxBadgeRight) {
                float badgeRight = Math.Min(badgeLeft + badgeTextWidth + 10f, maxBadgeRight);
                SKRect badgeRect = new SKRect(badgeLeft, screenRowTop + 3f, badgeRight, screenRowTop + nodeHeight - 3f);
                using var badgeBg = new SKPaint { Color = new SKColor(254, 243, 199), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var badgeBorder = new SKPaint { Color = new SKColor(217, 119, 6), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
                using var badgeTextPaint = new SKPaint { Color = new SKColor(146, 64, 14), IsAntialias = true };
                canvas.DrawRoundRect(badgeRect, 3f, 3f, badgeBg);
                canvas.DrawRoundRect(badgeRect, 3f, 3f, badgeBorder);
                canvas.Save();
                canvas.ClipRect(new SKRect(badgeRect.Left + 4f, badgeRect.Top, badgeRect.Right - 4f, badgeRect.Bottom));
                canvas.DrawText(badgeText, badgeRect.Left + 5f, screenRowTop + 15f, badgeFont, badgeTextPaint);
                canvas.Restore();
            }
        }
        canvas.Restore();

        currentY += nodeHeight + 4f;

        if (node.IsExpanded) {
            foreach (var child in node.Children) {
                totalBranchHeight += RenderTreeElement(canvas, child, currentX, ref currentY, currentDepth + 1, currentPath);
            }
        }
        return totalBranchHeight;
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        base.OnMouseDown(e);
        float viewableHeight = Height - HeaderHeight;

        // Ensure header interactions are checked against the top HeaderHeight band
        if (e.Y <= HeaderHeight) {
            if (destinationFileViewRect.Contains(e.X, e.Y)) {
                OpenDestinationViewer();
                return;
            }
            if (destinationFileEllipsisRect.Contains(e.X, e.Y)) {
                BrowseDestinationFile();
                return;
            }
            if (destinationFileEditRect.Contains(e.X, e.Y)) {
                EditDestinationSchema();
                return;
            }
            if (destinationFindRect.Contains(e.X, e.Y)) {
                ShowFindDialog();
                return;
            }
            if (destinationHelpRect.Contains(e.X, e.Y)) {
                string helpText =
            $"Load an existing X12 payload (.TXT, .EDI) to automatically infer and populate the appropriate destination schema before wiring fields from the source document.\r\n\r\n" +
            $"• Loaded files are retained in: {MainForm.WorkspaceStateFilePath}\r\n" +
            "• Right-click any element or attribute to assign a constant value or clear a mapping.\r\n" +
            "• Mapped nodes highlight in green, constant values show an amber badge, and unmapped fields remain grey.";
                HelpNotePopup.ShowHelp(
                    this,
                    destinationHelpRect,
                    "Destination Panel",
                    helpText);
                    return;
            }
            if (!destinationCollapseRect.IsEmpty && destinationCollapseRect.Contains(e.X, e.Y)) {
                SkiaMapperControl.ToggleTreeCollapse(_destinationRoot);
                destinationVirtualScrollY = 0f;
                RebuildNodeYCache();
                Invalidate();
                this.Parent?.Invalidate();
                return;
            }
            return;
        }

        if (maxDestinationContentHeight > viewableHeight) {
            float scrollbarWidth = 5f;
            float trackLeft = Width - scrollbarWidth - 4f;
            float trackTop = HeaderHeight + 4f;
            float trackHeight = viewableHeight - 8f;
            SKRect trackHitRect = new SKRect(trackLeft - 4f, trackTop, Width, trackTop + trackHeight);
            if (trackHitRect.Contains(e.X, e.Y)) {
                isDraggingDestinationScrollbar = true;
                scrollbarDragStartY = e.Y;
                scrollbarDragStartScrollY = destinationVirtualScrollY;
                Capture = true;
                return;
            }
        }

        float contentMouseY = e.Y - (HeaderHeight + 8f + destinationVirtualScrollY);
        if (_destinationRoot != null) {
            float traversalY = 0f;
            if (SkiaMapperControl.TryToggleNodeExpansion(_destinationRoot, contentMouseY, e.X, 4f, 0, ref traversalY)) {
                Invalidate();
                this.Parent?.Invalidate();
                return;
            }

            string matchedPath = string.Empty;
            if (SkiaMapperControl.FindNodePathAtPosition(_destinationRoot, contentMouseY, "", ref matchedPath)) {
                if (e.Button == MouseButtons.Right) {
                    _contextTargetNodePath = matchedPath;
                    _nodeContextMenu?.Show(this, e.Location);
                    return;
                }
                NodeClicked?.Invoke(this, matchedPath);
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        base.OnMouseMove(e);
        if (isDraggingDestinationScrollbar) {
            float trackHeight = (Height - HeaderHeight) - 8f;
            float updatedScrollY = SkiaMapperControl.ComputeDragScrollY(
                destinationVirtualScrollY,
                scrollbarDragStartScrollY,
                scrollbarDragStartY,
                e.Y,
                trackHeight,
                maxDestinationContentHeight);
            if (updatedScrollY != destinationVirtualScrollY) {
                destinationVirtualScrollY = updatedScrollY;
                Invalidate();
                this.Parent?.Invalidate();
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        base.OnMouseUp(e);
        if (isDraggingDestinationScrollbar) {
            isDraggingDestinationScrollbar = false;
            Capture = false;
        }
    }

    private void BrowseDestinationFile() {
        string filter = "XML & EDI Files (*.xml;*.edi;*.txt)|*.xml;*.edi;*.txt|XML Files (*.xml)|*.xml|EDI Files (*.edi;*.txt)|*.edi;*.txt|All Files (*.*)|*.*";
        using var ofd = new OpenFileDialog { Filter = filter, Title = "Select Destination(Target) XML or EDI payload" };
        if (ofd.ShowDialog() == DialogResult.OK) {
            string filePath = ofd.FileName;

            if (filePath.EndsWith(".edi", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) {
                try {
                    string? convertedXmlPath = MainForm.ConvertEdiFileToXml(filePath, nameof(BrowseDestinationFile));
                    if (convertedXmlPath == null) {
                        MessageBox.Show("No EDI interchanges were found in the selected file.", "EDI Parse Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    filePath = convertedXmlPath;
                } catch (Exception ex) {
                    MessageBox.Show($"Failed to parse EDI file:\n{ex.Message}", "EDI Parse Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            _isDestinationModified = false;
            _pendingDestinationXml = null;
            _destinationPath = filePath;
            UpdateDestinationWatcher();
            DestinationPathChanged?.Invoke(this, filePath);
            try {
                _destinationRoot = MainForm.LoadSchemaFromFile(filePath);
                MainForm.LogSink?.Invoke($"Loaded destination schema: {filePath}", "INFO", nameof(BrowseDestinationFile));
                DestinationSchemaReloaded?.Invoke(this, EventArgs.Empty);
            } catch (Exception ex) {
                MessageBox.Show($"Failed to load schema:\n{ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _destinationRoot = null;
            }
            Invalidate();
        }
    }

  
    private void OpenDestinationViewer() {
        _destinationPath = MainForm.DestinationPath;
        if (_isDestinationModified && !string.IsNullOrEmpty(_pendingDestinationXml)) {
            string previewPath = Path.Combine(Path.GetTempPath(), "SkiaMapper_DestinationPreview.xml");
            File.WriteAllText(previewPath, _pendingDestinationXml, new System.Text.UTF8Encoding(false));
            var viewerForm = new OutputViewerForm(previewPath, "Target schema (modified)");
            viewerForm.Show(this.FindForm());
            return;
        }
        if (!string.IsNullOrEmpty(_destinationPath) && File.Exists(_destinationPath)) {
            var viewerForm = new OutputViewerForm(_destinationPath, "Target schema");
            viewerForm.Show(this.FindForm());
        } else {
            MessageBox.Show("Destination file path is not set or file does not exist.", "File Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void EditDestinationSchema() {
        _destinationPath = MainForm.DestinationPath;
        if (!string.IsNullOrEmpty(_destinationPath) && File.Exists(_destinationPath)) {
            string xmlContent = !string.IsNullOrEmpty(_pendingDestinationXml)
                ? _pendingDestinationXml
                : File.ReadAllText(_destinationPath);
            MainForm.LogSink?.Invoke($"Loaded destination schema for editing: {_destinationPath}", "INFO", nameof(EditDestinationSchema));
            using var editor = new EditorDialog(xmlContent, "Destination XML Schema");
            if (editor.ShowDialog() == DialogResult.OK) {
                string savePath = !string.IsNullOrWhiteSpace(editor.SavedAsFilePath)
                    ? editor.SavedAsFilePath
                    : _destinationPath;
                _suppressWatcherReload = true;
                try {
                    File.WriteAllText(savePath, editor.ScriptContent, new System.Text.UTF8Encoding(false));
                } finally {
                    _suppressWatcherReload = false;
                }
                _isDestinationModified = false;
                _pendingDestinationXml = null;
                MainForm.LogSink?.Invoke($"Saved destination schema: {savePath}", "INFO", nameof(EditDestinationSchema));

                if (!string.Equals(savePath, _destinationPath, StringComparison.OrdinalIgnoreCase)) {
                    _destinationPath = savePath;
                    UpdateDestinationWatcher();
                    DestinationPathChanged?.Invoke(this, savePath);
                }

                if (!string.Equals(editor.ScriptContent, xmlContent, StringComparison.Ordinal)) {
                    ReloadEditedDestinationSchema(savePath);
                } else if (File.Exists(savePath)) {
                    _lastLoadedWriteTimeUtc = File.GetLastWriteTimeUtc(savePath);
                }
                Invalidate();
            }
        } else {
            MessageBox.Show("Destination file path is not set or file does not exist.", "File Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.Control && e.KeyCode == Keys.F) {
            ShowFindDialog();
            e.Handled = true;
        }
    }

    private void ShowFindDialog() {
        if (_findDialog == null || _findDialog.IsDisposed) {
            _findDialog = new SchemaFindDialog(
                "Find in Destination",
                _lastSearchQuery,
                FindNextText,
                ClearSearchHighlights);
        }
        if (!_findDialog.Visible) {
            _findDialog.Show(this.FindForm());
        } else {
            _findDialog.BringToFront();
        }
        _findDialog.FocusInput();
    }

    private (int index, int count) FindNextText(string query, bool resetIndex) {
        _lastSearchQuery = query;
        _orderedSearchMatches = SchemaFindDialog.FindMatchingTreePaths(
            _destinationRoot,
            query,
            path => GetNodeConstant(path));

        _searchMatches.Clear();
        foreach (var path in _orderedSearchMatches) {
            _searchMatches.Add(path);
        }

        if (_orderedSearchMatches.Count == 0) {
            _activeSearchMatchPath = null;
            _activeSearchIndex = -1;
            Invalidate();
            this.Parent?.Invalidate();
            return (-1, 0);
        }

        _activeSearchIndex = resetIndex || _activeSearchIndex < 0
            ? 0
            : (_activeSearchIndex + 1) % _orderedSearchMatches.Count;
        _activeSearchMatchPath = _orderedSearchMatches[_activeSearchIndex];

        RebuildNodeYCache();
        if (_destinationNodeYCache.TryGetValue(_activeSearchMatchPath, out float contentY)) {
            float viewableHeight = Math.Max(0f, Height - HeaderHeight);
            destinationVirtualScrollY = SchemaFindDialog.ComputeScrollToNodeY(contentY, viewableHeight, maxDestinationContentHeight);
        }

        Invalidate();
        this.Parent?.Invalidate();
        return (_activeSearchIndex, _orderedSearchMatches.Count);
    }

    private void ClearSearchHighlights() {
        _searchMatches.Clear();
        _orderedSearchMatches.Clear();
        _activeSearchMatchPath = null;
        _activeSearchIndex = -1;
        Invalidate();
    }

    protected override void Dispose(bool disposing) {
        if (disposing) {
            _destinationWatcher?.Dispose();
            _destinationWatcher = null;
            _findDialog?.Dispose();
            _findDialog = null;
        }
        base.Dispose(disposing);
    }

    private sealed class Utf8StringWriter : StringWriter {
        public override System.Text.Encoding Encoding => new System.Text.UTF8Encoding(false);
    }
}