using Microsoft.CodeAnalysis.CSharp.Syntax;
using SkiaMapper.Forms;
using SkiaMapper.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using System.Xml.Xsl;

namespace SkiaMapper.Controls;

public class SkiaMapperControl : SKControl {
    #region Fields and Properties
    public enum PaintArea {
        LeftPanel,
        MiddlePanel,
        RightPanel
    }

    // --- Segregated Sub-Control ---
    public SourceSchemaControl SourcePanelControl { get; private set; }
    public DestinationSchemaControl DestinationPanelControl { get; private set; }
    private PaletteOverlayControl? _paletteOverlay;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SchemaNode? DestinationRoot {
        get => DestinationPanelControl?.DestinationRoot;
        set {
            if (DestinationPanelControl != null) DestinationPanelControl.DestinationRoot = value;
        }
    }

    public bool IsDestinationModified => DestinationPanelControl?.IsDestinationModified ?? false;
    public bool SaveDestinationDocument() => DestinationPanelControl?.SaveDestinationDocument() ?? true;

    // Panel Dimension Metrics (Splitters)
    private float leftTreeWidth = 280f;
    private float rightTreeWidth = 280f;
    private const float SplitterWidth = 5f;

    // Tool Palette Window Metrics
    private SKRect paletteBounds = new(310f, 30f, 550f, 450f);
    private const float PaletteHeaderHeight = 64f;
    private bool isDraggingPalette = false;
    private PointF paletteDragOffset;
    private bool isPaletteExpanded = true;
    private readonly float expandedPaletteHeight = 420f;

    // Drag-and-Drop / Interactive Link State Tracking
    private FunctoidDefinition? draggingPaletteFunctoid = null;
    private PointF paletteItemDragOffset;
    private Dictionary<FunctoidDefinition, SKRect> renderedItemHitboxes = new();
    private FunctoidInstance? draggingCanvasInstance = null;
    private PointF canvasInstanceDragOffset;

    // Active Splitter/Line Drag Tracking
    private bool isResizingLeft = false;
    private bool isResizingRight = false;
    private bool isCanvasDirty = false;
    private PointF lastMousePos;

    // Header Button hit boxes
    private SKRect saveBtnRect;
    private SKRect loadBtnRect;
    private SKRect clearBtnRect;
    private SKRect executeXsltBtnRect;
    private SKRect xsltFileEllipsisRect;
    private SKRect showOutputCheckboxRect;
    private SKRect toolboxHelpRect;

    private bool showOutputChecked = true;

    private ContextMenuStrip functoidContextMenu;
    private ContextMenuStrip connectionContextMenu;
    private FunctoidInstance? contextTargetInstance = null;
    private FunctoidInstance? selectedCanvasInstance = null;
    private MappingConnection? selectedConnection = null;
    private MappingConnection? contextTargetConnection = null;

    private float toolboxVirtualScrollY = 0f;
    private float maxToolboxContentHeight = 0f;
    private bool isDraggingToolboxScrollbar = false;
    private float toolboxScrollbarDragStartY = 0f;
    private float toolboxScrollbarDragStartScrollY = 0f;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public SchemaNode? SourceRoot {
        get => SourcePanelControl?.SourceRoot;
        set {
            if (SourcePanelControl != null) SourcePanelControl.SourceRoot = value;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public List<FunctoidCategory> FunctoidCategories { get; set; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public List<FunctoidDefinition> AvailableFunctoids { get; set; } = new();

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ObservableCollection<FunctoidInstance> ActiveFunctoids { get; } = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ObservableCollection<MappingConnection> Connections { get; } = [];

    private ConnectionEndpoint? dragSource = null;
    private PointF currentDragPoint;

    // Maps destination node paths string to its exact Y-coordinate
    private readonly Dictionary<string, float> _destinationNodeYCache = [];

    private readonly SKFont _headerButtonFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 12f);
    private readonly SKFont _headerTitleFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 11f);
    private readonly SKFont _ghostFont = new(SKTypeface.Default, 12f);

    private SKTypeface? iconTypeface;
    private SKFont? iconFont;

    #endregion Properties and Fields

    public SkiaMapperControl() {
        this.DoubleBuffered = true;
        this.Dock = DockStyle.Fill;
        this.SetStyle(ControlStyles.Selectable, true);

        // 1. Initialize Context Menus
        functoidContextMenu = new ContextMenuStrip();
        var editScriptItem = new ToolStripMenuItem("Configure Script Block...");
        editScriptItem.Click += EditScriptItem_Click;
        functoidContextMenu.Items.Add(editScriptItem);

        var renameFunctoidItem = new ToolStripMenuItem("Rename Functoid...");
        renameFunctoidItem.Click += RenameFunctoidItem_Click;
        functoidContextMenu.Items.Add(renameFunctoidItem);

        var duplicateFunctoidItem = new ToolStripMenuItem("Duplicate Functoid");
        duplicateFunctoidItem.Click += DuplicateFunctoidItem_Click;
        functoidContextMenu.Items.Add(duplicateFunctoidItem);

        var deleteFunctoidItem = new ToolStripMenuItem("Delete Functoid");
        deleteFunctoidItem.Click += DeleteFunctoidItem_Click;
        functoidContextMenu.Items.Add(deleteFunctoidItem);

        connectionContextMenu = new ContextMenuStrip();
        var deleteConnItem = new ToolStripMenuItem("Delete Connection Wire");
        deleteConnItem.Click += DeleteConnectionItem_Click;
        connectionContextMenu.Items.Add(deleteConnItem);

        // 2. Mouse Wheel and Change Events
        this.MouseWheel += SkiaMapperControl_MouseWheel;
        ActiveFunctoids.CollectionChanged += OnCanvasStructureChanged;
        Connections.CollectionChanged += OnCanvasStructureChanged;

        // 3. Load Embedded Icon Font
        try {
            var assembly = Assembly.GetExecutingAssembly();
            string resourceName = "SkiaMapper.MaterialIcons-Regular.ttf";
            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null) {
                iconTypeface = SKTypeface.FromStream(stream);
                iconFont = new SKFont(iconTypeface, 14f);
            }
        } catch {
            // Fallback font handling
        }

        // 4. Instantiate & Wire Up Segregated Source & Destination Panel Controls
        InitializeSourcePanelControl();
        InitializeDestinationPanelControl();
    }

    private void InitializeSourcePanelControl() {
        SourcePanelControl = new SourceSchemaControl {
            Dock = DockStyle.None,
            Width = (int)leftTreeWidth
        };

        SourcePanelControl.NodeDragStarted += (s, args) => {
            dragSource = new ConnectionEndpoint {
                Type = ConnectionEndpointType.SourceNode,
                NodePath = args.NodePath
            };
            SourcePanelControl.SetDraggingNodePath(args.NodePath);
            currentDragPoint = new PointF(args.ScreenPoint.X, args.ScreenPoint.Y);
            this.Capture = true;
            Invalidate();
        };

        SourcePanelControl.SourcePathChanged += (s, path) => {
            MainForm.SourcePath = path;
            isCanvasDirty = false;
        };

        SourcePanelControl.SourceSchemaReloaded += (s, args) => {
            ResetCanvasState();
        };

        SourcePanelControl.MarkedRegionRemoved += (s, region) => {
            if (region == null) return;
            string regionNodePath = region.ToNodePath();
            var staleWires = Connections
                .Where(c => c.Source?.Type == ConnectionEndpointType.SourceNode &&
                            string.Equals(c.Source.NodePath, regionNodePath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var wire in staleWires) {
                Connections.Remove(wire);
            }
            SyncConnectedSourcePaths();
            Invalidate();
        };

        SourcePanelControl.MarkedRegionsChanged += (s, args) => {
            isCanvasDirty = true;
            Invalidate();
        };

        this.Controls.Add(SourcePanelControl);
    }

    private void InitializeDestinationPanelControl() {
        DestinationPanelControl = new DestinationSchemaControl {
            Dock = DockStyle.None
        };

        DestinationPanelControl.DestinationPathChanged += (s, path) => {
            MainForm.DestinationPath = path;
            isCanvasDirty = false;
        };

        DestinationPanelControl.DestinationSchemaReloaded += (s, args) => {
            ResetCanvasState();
        };

        DestinationPanelControl.DestinationSchemaEdited += (s, args) => {
            PreserveMappingsAfterDestinationEdit();
        };

        DestinationPanelControl.SetConstantRequested += (s, nodePath) => {
            PromptAndAttachConstantToDestination(nodePath);
        };

        DestinationPanelControl.ClearMappingRequested += (s, nodePath) => {
            ClearDestinationNodeMapping(nodePath);
        };

        this.Controls.Add(DestinationPanelControl);

        _paletteOverlay = new PaletteOverlayControl(this);
        this.Controls.Add(_paletteOverlay);
        SyncPaletteOverlayBounds();
    }

    private void ClearDestinationNodeMapping(string nodePath) {
        var incoming = Connections
            .Where(c => c.Target?.Type == ConnectionEndpointType.DestinationNode && c.Target.NodePath == nodePath)
            .ToList();
        bool hadConstant = DestinationPanelControl.GetNodeConstant(nodePath) != null;
        if (incoming.Count == 0 && !hadConstant) return;

        foreach (var conn in incoming) {
            Connections.Remove(conn);
        }

        // Remove orphaned constant functoid blocks that were only serving this destination node
        foreach (var conn in incoming) {
            if (conn.Source?.Type == ConnectionEndpointType.Functoid && conn.Source.FunctoidInstanceId.HasValue) {
                var fid = conn.Source.FunctoidInstanceId.Value;
                bool stillConnected = Connections.Any(c => c.Source?.FunctoidInstanceId == fid || c.Target?.FunctoidInstanceId == fid);
                if (!stillConnected) {
                    var inst = ActiveFunctoids.FirstOrDefault(f => f.Id == fid);
                    if (inst != null && inst.Definition?.Name == "String Constant") {
                        ActiveFunctoids.Remove(inst);
                    }
                }
            }
        }

        if (hadConstant) {
            DestinationPanelControl.SetNodeConstant(nodePath, null);
            DestinationPanelControl.UpdateDestinationXmlConstant(nodePath, null);
        }

        isCanvasDirty = true;
        Invalidate();
    }

    private void PromptAndAttachConstantToDestination(string nodePath) {
        if (string.IsNullOrWhiteSpace(nodePath)) return;

        string initialValue = DestinationPanelControl.GetNodeConstant(nodePath) ?? string.Empty;

        string leafName = nodePath.Split('/').LastOrDefault() ?? nodePath;
        using var dialog = new Form {
            Text = $"Set Constant Value - {leafName}",
            Width = 420,
            Height = 165,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false
        };

        var label = new Label {
            Text = $"Target: {nodePath}",
            Left = 12,
            Top = 12,
            Width = 380,
            AutoEllipsis = true
        };
        var textBox = new TextBox {
            Text = initialValue,
            Left = 12,
            Top = 38,
            Width = 380
        };
        var lengthLabel = new Label {
            Text = $"Length: {initialValue.Length}",
            Left = 12,
            Top = 81,
            Width = 210,
            ForeColor = Color.DimGray
        };
        textBox.TextChanged += (s, e) => {
            lengthLabel.Text = $"Length: {textBox.Text.Length}";
        };
        var okBtn = new Button {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Left = 232,
            Top = 76,
            Width = 75
        };
        var cancelBtn = new Button {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Left = 317,
            Top = 76,
            Width = 75
        };

        dialog.Controls.AddRange(new Control[] { label, textBox, lengthLabel, okBtn, cancelBtn });
        dialog.AcceptButton = okBtn;
        dialog.CancelButton = cancelBtn;

        if (dialog.ShowDialog(this.FindForm()) != DialogResult.OK) return;

        string constantValue = textBox.Text ?? string.Empty;

        // Replace any existing incoming wire to this destination node so the constant is unambiguous
        ClearDestinationNodeMapping(nodePath);
        DestinationPanelControl.SetNodeConstant(nodePath, constantValue);
        DestinationPanelControl.UpdateDestinationXmlConstant(nodePath, constantValue);
        isCanvasDirty = true;

        MainForm.LogSink?.Invoke($"Set constant '{constantValue}' on {nodePath}", "MAP", nameof(PromptAndAttachConstantToDestination));
        Invalidate();
    }

    private void ResetCanvasState() {
        ActiveFunctoids.Clear();
        Connections.Clear();
        DestinationPanelControl?.ClearAllConstants();
        dragSource = null;
        draggingCanvasInstance = null;
        selectedCanvasInstance = null;
        selectedConnection = null;
        contextTargetInstance = null;
        contextTargetConnection = null;
        isCanvasDirty = false;
        SourcePanelControl?.SetDraggingNodePath(null);
        SourcePanelControl?.SetHighlightedWireSourcePaths(null);
        SyncConnectedSourcePaths();
        Invalidate();
    }

    private void PreserveMappingsAfterDestinationEdit() {
        var validDestPaths = new HashSet<string>(StringComparer.Ordinal);
        CollectSchemaNodePaths(DestinationRoot, string.Empty, validDestPaths);

        var staleConnections = Connections
            .Where(c => c.Target?.Type == ConnectionEndpointType.DestinationNode &&
                        (string.IsNullOrWhiteSpace(c.Target.NodePath) || !validDestPaths.Contains(c.Target.NodePath)))
            .ToList();

        if (staleConnections.Count > 0) {
            foreach (var conn in staleConnections) {
                if (ReferenceEquals(contextTargetConnection, conn)) contextTargetConnection = null;
                if (ReferenceEquals(selectedConnection, conn)) SetSelectedConnection(null);
                Connections.Remove(conn);
            }
            isCanvasDirty = true;
        }

        DestinationPanelControl?.PruneConstantsNotIn(validDestPaths);
        SyncConnectedSourcePaths();
        SyncHighlightedWireToSourcePanel();
        DestinationPanelControl?.Invalidate();
        Invalidate();
    }

    private static void CollectSchemaNodePaths(SchemaNode? node, string parentPath, HashSet<string> paths) {
        if (node == null) return;
        string currentPath = string.IsNullOrEmpty(parentPath) ? node.Name : $"{parentPath}/{node.Name}";
        paths.Add(currentPath);
        if (node.Children != null) {
            foreach (var child in node.Children) {
                CollectSchemaNodePaths(child, currentPath, paths);
            }
        }
    }

    private void SetSelectedConnection(MappingConnection? conn) {
        selectedConnection = conn;
        if (conn != null) {
            selectedCanvasInstance = null;
        }
        SyncHighlightedWireToSourcePanel();
        Invalidate();
    }

    private void SyncHighlightedWireToSourcePanel() {
        if (SourcePanelControl == null) return;

        if (selectedConnection == null) {
            SourcePanelControl.SetHighlightedWireSourcePaths(null);
            return;
        }

        var sourcePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitedFunctoids = new HashSet<Guid>();
        var functoidQueue = new Queue<Guid>();

        if (selectedConnection.Source?.Type == ConnectionEndpointType.SourceNode &&
            !string.IsNullOrWhiteSpace(selectedConnection.Source.NodePath)) {
            sourcePaths.Add(selectedConnection.Source.NodePath);
        } else if (selectedConnection.Source?.Type == ConnectionEndpointType.Functoid &&
                   selectedConnection.Source.FunctoidInstanceId.HasValue) {
            functoidQueue.Enqueue(selectedConnection.Source.FunctoidInstanceId.Value);
        }

        while (functoidQueue.Count > 0) {
            Guid fid = functoidQueue.Dequeue();
            if (!visitedFunctoids.Add(fid)) continue;

            foreach (var incoming in Connections) {
                if (incoming.Target?.Type != ConnectionEndpointType.Functoid ||
                    incoming.Target.FunctoidInstanceId != fid) {
                    continue;
                }

                if (incoming.Source?.Type == ConnectionEndpointType.SourceNode &&
                    !string.IsNullOrWhiteSpace(incoming.Source.NodePath)) {
                    sourcePaths.Add(incoming.Source.NodePath);
                } else if (incoming.Source?.Type == ConnectionEndpointType.Functoid &&
                           incoming.Source.FunctoidInstanceId.HasValue) {
                    functoidQueue.Enqueue(incoming.Source.FunctoidInstanceId.Value);
                }
            }
        }

        SourcePanelControl.SetHighlightedWireSourcePaths(sourcePaths);
    }

    private void SyncConnectedSourcePaths() {
        if (SourcePanelControl != null) {
            var sourcePaths = Connections
                .Where(c => c.Source?.Type == ConnectionEndpointType.SourceNode && !string.IsNullOrEmpty(c.Source.NodePath))
                .Select(c => c.Source.NodePath);
            SourcePanelControl.SetConnectedNodePaths(sourcePaths);
        }

        if (DestinationPanelControl != null) {
            var destPaths = Connections
                .Where(c => c.Target?.Type == ConnectionEndpointType.DestinationNode && !string.IsNullOrEmpty(c.Target.NodePath))
                .Select(c => c.Target.NodePath);
            DestinationPanelControl.SetConnectedNodePaths(destPaths);
        }
    }

    protected override void OnLayout(LayoutEventArgs levent) {
        base.OnLayout(levent);
        if (SourcePanelControl != null) {
            SourcePanelControl.Location = new System.Drawing.Point(0, 0);
            SourcePanelControl.Size = new System.Drawing.Size((int)leftTreeWidth, Height);
        }
        if (DestinationPanelControl != null) {
            int rightLeft = (int)(Width - rightTreeWidth);
            DestinationPanelControl.Location = new System.Drawing.Point(rightLeft, 0);
            DestinationPanelControl.Size = new System.Drawing.Size((int)rightTreeWidth, Height);
        }
        SyncPaletteOverlayBounds();
    }

    protected override void OnInvalidated(InvalidateEventArgs e) {
        base.OnInvalidated(e);
        _paletteOverlay?.Invalidate();
    }

    private void SyncPaletteOverlayBounds() {
        if (_paletteOverlay == null) return;
        float currentHeight = isPaletteExpanded ? expandedPaletteHeight : PaletteHeaderHeight;
        paletteBounds = new SKRect(paletteBounds.Left, paletteBounds.Top, paletteBounds.Right, paletteBounds.Top + currentHeight);

        int left = (int)Math.Floor(paletteBounds.Left);
        int top = (int)Math.Floor(paletteBounds.Top);
        int width = Math.Max(1, (int)Math.Ceiling(paletteBounds.Width) + 1);
        int height = Math.Max(1, (int)Math.Ceiling(currentHeight) + 1);

        if (_paletteOverlay.Left != left || _paletteOverlay.Top != top ||
            _paletteOverlay.Width != width || _paletteOverlay.Height != height) {
            _paletteOverlay.Bounds = new Rectangle(left, top, width, height);
            using var path = new System.Drawing.Drawing2D.GraphicsPath();
            const int d = 12;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(width - d, 0, d, d, 270, 90);
            path.AddArc(width - d, height - d, d, d, 0, 90);
            path.AddArc(0, height - d, d, d, 90, 90);
            path.CloseFigure();
            var oldRegion = _paletteOverlay.Region;
            _paletteOverlay.Region = new Region(path);
            oldRegion?.Dispose();
        }
        _paletteOverlay.BringToFront();
    }

    private void OnCanvasStructureChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) {
        isCanvasDirty = true;
        SyncConnectedSourcePaths();
    }

    private void BtnExecuteTransform_Click(object? sender, EventArgs e) {
        try {
            using (new WaitCursorScope()) {
                var generator = new SkiaMapper.Services.XsltMapGenerator(
                    this.ActiveFunctoids,
                    this.Connections,
                    this.SourcePanelControl?.MarkedRegions,
                    this.DestinationPanelControl?.GetAllConstants());
                generator.GenerateAndSaveMap();

                var xslt = new XslCompiledTransform();
                using (var reader = XmlReader.Create(MainForm.XsltPath)) {
                    xslt.Load(reader);
                }
                MainForm.LogSink?.Invoke($"Loaded XSLT stylesheet: {MainForm.XsltPath}", "XSLT", nameof(BtnExecuteTransform_Click));

                var args = new XsltArgumentList();
                object extensionInstance = generator.BuildDynamicExtensionObject();
                args.AddExtensionObject("urn:my-scripts", extensionInstance);

                // Handle source XML reader dynamically based on whether it's an actual PDF or XML document
                XmlReader sourceXmlReader;
                bool isPdf = !string.IsNullOrEmpty(MainForm.SourcePath) && MainForm.SourcePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

                if (isPdf) {
                    string pdfXmlContent = SourcePanelControl != null
                        ? SourcePanelControl.BuildPdfSourceXml()
                        : SkiaMapper.Adapters.PdfSourcePlugin.GetPdfContentAsXmlString(MainForm.SourcePath);
                    sourceXmlReader = XmlReader.Create(new StringReader(pdfXmlContent));
                    MainForm.LogSink?.Invoke($"Loaded PDF source data: {MainForm.SourcePath}", "INFO", nameof(BtnExecuteTransform_Click));
                    if (SourcePanelControl != null) {
                        foreach (var tbl in SourcePanelControl.MarkedRegions.Where(r => r.IsTable || (r.Name?.StartsWith("Table_", StringComparison.OrdinalIgnoreCase) ?? false))) {
                            MainForm.LogSink?.Invoke($"{tbl.Name} XML:\n{tbl.ExtractedText}", "INFO", nameof(BtnExecuteTransform_Click));
                        }
                    }
                } else {
                    sourceXmlReader = XmlReader.Create(MainForm.SourcePath);
                    MainForm.LogSink?.Invoke($"Loaded source XML: {MainForm.SourcePath}", "INFO", nameof(BtnExecuteTransform_Click));
                }

                using (sourceXmlReader)
                using (var xmlWriter = XmlWriter.Create("POoutput.xml", xslt.OutputSettings)) {
                    xslt.Transform(sourceXmlReader, args, xmlWriter);
                }
                MainForm.LogSink?.Invoke($"Saved transform output: {Path.GetFullPath("POoutput.xml")}", "INFO", nameof(BtnExecuteTransform_Click));
            }

            if (showOutputChecked) {
                try {
                    var viewerForm = new SkiaMapper.Forms.OutputViewerForm("POoutput.xml", "Transformed output");
                    var frm = this.FindForm();
                    viewerForm.Show(frm);
                    if (!string.IsNullOrEmpty(viewerForm.RawText)) {
                        Clipboard.SetText(viewerForm.RawText);
                        MainForm.LogSink?.Invoke("Output copied to Clipboard..", "INFO", nameof(BtnExecuteTransform_Click));
                    }
                } catch (Exception ex) {
                    System.Diagnostics.Debug.WriteLine($"Failed to open output viewer form: {ex.Message}");
                }
            } else {
                AutoFadeMessageBox.Show("XSLT transformation executed successfully!", "Execution Complete", 5000);
            }
        } catch (Exception ex) {
            ErrorHelper.HandleException(ex, "parsing error");
            AutoFadeMessageBox.Show("Error during xslt transformation, Error copied to clipboard", "failed", 5000);
        }
    }

    private void SkiaMapperControl_MouseWheel(object? sender, MouseEventArgs e) {
        float centerLeft = leftTreeWidth;
        float centerRight = Width - rightTreeWidth;

        if (e.X >= centerLeft && e.X <= centerRight) {
            FunctoidInstance? hoveredFunctoid = ActiveFunctoids.LastOrDefault(f => {
                float absX = centerLeft + f.X;
                return e.X >= absX && e.X <= absX + f.Width &&
                       e.Y >= f.Y && e.Y <= f.Y + f.Height;
            });

            if (hoveredFunctoid != null) {
                float scaleFactor = e.Delta > 0 ? 1.05f : 0.95f;
                hoveredFunctoid.Width = Math.Clamp(hoveredFunctoid.Width * scaleFactor, 80f, 300f);
                hoveredFunctoid.Height = Math.Clamp(hoveredFunctoid.Height * scaleFactor, 40f, 150f);
                Invalidate();
                return;
            }
        }

        if (isPaletteExpanded && paletteBounds.Contains(e.X, e.Y)) {
            float viewableHeight = paletteBounds.Height - PaletteHeaderHeight - 12f;
            maxToolboxContentHeight = CalculateTotalToolboxContentHeight();

            if (maxToolboxContentHeight <= viewableHeight) {
                toolboxVirtualScrollY = 0f;
                Invalidate();
                return;
            }

            int scrollDelta = e.Delta > 0 ? 30 : -30;
            toolboxVirtualScrollY += scrollDelta;
            float minScrollY = -(maxToolboxContentHeight - viewableHeight);
            toolboxVirtualScrollY = Math.Clamp(toolboxVirtualScrollY, minScrollY, 0f);
            Invalidate();
            return;
        }
    }

    private float CalculateTotalToolboxContentHeight() {
        float itemHeight = 24f;
        float categoryHeaderHeight = 22f;
        float totalHeight = 0f;

        foreach (var category in FunctoidCategories) {
            totalHeight += categoryHeaderHeight + 4f;
            if (category.IsExpanded) {
                foreach (var functoid in AvailableFunctoids) {
                    if (functoid.CategoryId != category.Id) continue;
                    totalHeight += itemHeight + 4f;
                }
            }
            totalHeight += 6f;
        }
        return totalHeight;
    }

    private void RemoveFunctoidAndConnections(FunctoidInstance instance) {
        Guid targetId = instance.Id;
        var connectionsToRemove = Connections.Where(c =>
            (c.Source?.Type == ConnectionEndpointType.Functoid && c.Source.FunctoidInstanceId == targetId) ||
            (c.Target?.Type == ConnectionEndpointType.Functoid && c.Target.FunctoidInstanceId == targetId)
        ).ToArray();

        foreach (var connection in connectionsToRemove) {
            RemoveConnection(connection);
        }

        ActiveFunctoids.Remove(instance);
        if (selectedCanvasInstance == instance) selectedCanvasInstance = null;
        if (contextTargetInstance == instance) contextTargetInstance = null;
        Invalidate();
    }

    private void RemoveConnection(MappingConnection connection) {
        bool wasSelected = ReferenceEquals(selectedConnection, connection);
        Connections.Remove(connection);
        if (ReferenceEquals(contextTargetConnection, connection)) contextTargetConnection = null;
        if (wasSelected) {
            SetSelectedConnection(null);
        } else {
            Invalidate();
        }
    }

    private void DeleteFunctoidItem_Click(object? sender, EventArgs e) {
        if (contextTargetInstance != null) {
            RemoveFunctoidAndConnections(contextTargetInstance);
        }
    }

    private void DeleteConnectionItem_Click(object? sender, EventArgs e) {
        if (contextTargetConnection != null) {
            RemoveConnection(contextTargetConnection);
        }
    }

    private void EditScriptItem_Click(object? sender, EventArgs e) {
        if (contextTargetInstance != null) {
            using var editor = new EditorDialog(contextTargetInstance, this);
            if (editor.ShowDialog() == DialogResult.OK) {
                isCanvasDirty = true;
                Invalidate();
            }
        }
    }

    private void RenameFunctoidItem_Click(object? sender, EventArgs e) {
        if (contextTargetInstance == null) return;

        string currentName = !string.IsNullOrWhiteSpace(contextTargetInstance.CustomDisplayName)
            ? contextTargetInstance.CustomDisplayName
            : (contextTargetInstance.IsScriptCustomized && !string.IsNullOrEmpty(contextTargetInstance.CustomMethodName)
                ? contextTargetInstance.CustomMethodName
                : (!string.IsNullOrWhiteSpace(contextTargetInstance.Definition?.Name)
                    ? contextTargetInstance.Definition.Name
                    : contextTargetInstance.GetActualMethodName()));

        using var dialog = new Form {
            Text = "Rename Functoid",
            Width = 360,
            Height = 145,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false
        };
        var label = new Label {
            Text = "Functoid display name (leave empty to reset):",
            Left = 12,
            Top = 12,
            Width = 320
        };
        var textBox = new TextBox {
            Text = currentName,
            Left = 12,
            Top = 36,
            Width = 320
        };
        var okButton = new Button {
            Text = "OK",
            DialogResult = DialogResult.OK,
            Left = 176,
            Top = 70,
            Width = 75
        };
        var cancelButton = new Button {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Left = 257,
            Top = 70,
            Width = 75
        };
        dialog.Controls.AddRange(new Control[] { label, textBox, okButton, cancelButton });
        dialog.AcceptButton = okButton;
        dialog.CancelButton = cancelButton;

        if (dialog.ShowDialog(this.FindForm()) == DialogResult.OK) {
            string trimmed = textBox.Text.Trim();
            contextTargetInstance.CustomDisplayName = string.IsNullOrEmpty(trimmed) ? null : trimmed;
            isCanvasDirty = true;
            Invalidate();
        }
    }

    private void DuplicateFunctoidItem_Click(object? sender, EventArgs e) {
        if (contextTargetInstance != null) {
            var duplicatedInstance = new FunctoidInstance {
                Id = Guid.NewGuid(),
                X = contextTargetInstance.X + 25f,
                Y = contextTargetInstance.Y + 25f,
                Width = contextTargetInstance.Width,
                Height = contextTargetInstance.Height,
                Definition = contextTargetInstance.Definition?.Clone()!,
                CustomScriptBody = contextTargetInstance.CustomScriptBody,
                CustomMethodName = contextTargetInstance.CustomMethodName,
                CustomDisplayName = contextTargetInstance.CustomDisplayName
            };

            ActiveFunctoids.Add(duplicatedInstance);
            selectedCanvasInstance = duplicatedInstance;
            contextTargetInstance = null;
            Invalidate();
        }
    }

    public int GetFunctoidInputCount(FunctoidInstance instance) {
        if (instance?.Definition == null) return 1;
        int baseCount = instance.Definition.InputParametersCount;
        bool isVariadic = instance.Definition.IsVariable;

        int maxConnectedIndex = -1;
        if (Connections != null) {
            var inputs = Connections.Where(c =>
                c.Target != null &&
                c.Target.Type == ConnectionEndpointType.Functoid &&
                c.Target.FunctoidInstanceId == instance.Id);

            if (inputs.Any()) {
                maxConnectedIndex = inputs.Max(c => c.Target.InputIndex);
            }
        }

        if (isVariadic) {
            return Math.Max(baseCount, maxConnectedIndex + 2);
        }
        return baseCount;
    }

    private float GetFunctoidInputSlotY(FunctoidInstance instance, int slotIndex) {
        int totalSlots = GetFunctoidInputCount(instance);
        float slotHeight = instance.Height / totalSlots;
        return instance.Y + (slotIndex * slotHeight) + (slotHeight / 2f);
    }

    #region Paint and Render methods

    protected override void OnPaintSurface(SKPaintSurfaceEventArgs e) {
        if (DesignMode || LicenseManager.UsageMode == LicenseUsageMode.Designtime) {
            return;
        }

        base.OnPaintSurface(e);

        var canvas = e.Surface.Canvas;
        int w = e.Info.Width;
        int h = e.Info.Height;
        canvas.Clear(SKColors.White);

        float centerLeft = leftTreeWidth;
        float centerRight = w - rightTreeWidth;

        using var bgPaint = new SKPaint();

        // 1. Render Middle Panel Workspace Canvas
        bgPaint.Color = new SKColor(245, 247, 250);
        canvas.DrawRect(centerLeft, 0, centerRight - centerLeft, h, bgPaint);
        RenderActiveGridFunctoids(canvas, centerLeft);

        // 2. Floating Tool Palette Window is rendered by _paletteOverlay in front of all child panels

        // 3. Layout Splitter Bars
        bgPaint.Color = SKColors.DarkGray;
        canvas.DrawRect(leftTreeWidth - 2, 0, SplitterWidth, h, bgPaint);
        canvas.DrawRect(centerRight - 3, 0, SplitterWidth, h, bgPaint);

        // 4. Map Wire Connections
        RenderMapConnections(canvas);

        // 5. Live Dragging Connection Line
        if (dragSource != null) {
            using var dragPaint = new SKPaint { Color = SKColors.Orange, StrokeWidth = 2f, IsAntialias = true, Style = SKPaintStyle.Stroke };
            using var previewPath = new SKPath();

            SKPoint portStartPoint = GetSourceEndpointLocation(dragSource);
            if (portStartPoint.IsEmpty) {
                portStartPoint = new SKPoint((float)currentDragPoint.X, (float)currentDragPoint.Y);
            }
            previewPath.MoveTo(portStartPoint.X, portStartPoint.Y);

            SKPoint targetPoint = new SKPoint(lastMousePos.X, lastMousePos.Y);

            if (dragSource.Type != ConnectionEndpointType.DestinationNode) {
                foreach (var instance in ActiveFunctoids) {
                    float absFunctoidX = centerLeft + instance.X;
                    SKRect hitBox = new SKRect(absFunctoidX, instance.Y, absFunctoidX + instance.Width, instance.Y + instance.Height);

                    if (hitBox.Contains(lastMousePos.X, lastMousePos.Y) && lastMousePos.X <= hitBox.MidX) {
                        int maxParams = GetFunctoidInputCount(instance);
                        float relativeY = lastMousePos.Y - instance.Y;
                        float sectorHeight = instance.Height / (maxParams > 0 ? maxParams : 1);
                        int hoveredSlotIndex = (int)(relativeY / sectorHeight);

                        if (hoveredSlotIndex < 0) hoveredSlotIndex = 0;
                        if (hoveredSlotIndex >= maxParams) hoveredSlotIndex = maxParams - 1;

                        targetPoint = new SKPoint(absFunctoidX, GetFunctoidInputSlotY(instance, hoveredSlotIndex));
                        break;
                    }
                }
            }

            float controlOffset = Math.Max(30f, Math.Abs(targetPoint.X - portStartPoint.X) * 0.5f);
            float cp1X = portStartPoint.X + controlOffset;
            float cp1Y = portStartPoint.Y;
            float cp2X = targetPoint.X - controlOffset;
            float cp2Y = targetPoint.Y;

            previewPath.CubicTo(cp1X, cp1Y, cp2X, cp2Y, targetPoint.X, targetPoint.Y);
            canvas.DrawPath(previewPath, dragPaint);
        }

        // 6. Ghost Palette Drag Box
        if (draggingPaletteFunctoid != null) {
            using var ghostBoxPaint = new SKPaint { Color = new SKColor(52, 152, 219, 160), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var ghostBorderPaint = new SKPaint { Color = new SKColor(41, 128, 185), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
            using var ghostTextPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

            float ghostX = lastMousePos.X - paletteItemDragOffset.X;
            float ghostY = lastMousePos.Y - paletteItemDragOffset.Y;
            SKRect ghostRect = new SKRect(ghostX, ghostY, ghostX + 110f, ghostY + 36f);

            canvas.DrawRoundRect(ghostRect, 4f, 4f, ghostBoxPaint);
            canvas.DrawRoundRect(ghostRect, 4f, 4f, ghostBorderPaint);
            canvas.DrawText(draggingPaletteFunctoid.Name, ghostRect.MidX, ghostRect.MidY + 4f, SKTextAlign.Center, _ghostFont, ghostTextPaint);
        }
    }

    private void RenderActiveGridFunctoids(SKCanvas canvas, float centerLeft) {
        using var gFont = new SKFont(SKTypeface.Default);
        using var boxPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        using var accentPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        using var borderPaint = new SKPaint { Color = new SKColor(210, 215, 220), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
        using var textPaint = new SKPaint { Color = new SKColor(50, 50, 50), IsAntialias = true };
        using var portPaint = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var portBorder = new SKPaint { Color = new SKColor(120, 130, 140), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
        using var modifiedIndicatorPaint = new SKPaint { Color = new SKColor(231, 76, 60), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var modifiedIndicatorBorder = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };

        foreach (var instance in ActiveFunctoids) {
            float absX = centerLeft + instance.X;
            SKRect rect = new(absX, instance.Y, absX + instance.Width, instance.Y + instance.Height);

            SKColor catColor = GetFunctoidCategoryColor(instance);
            boxPaint.Color = catColor.WithAlpha(35);
            accentPaint.Color = catColor;

            canvas.DrawRoundRect(rect, 4f, 4f, boxPaint);

            float accentBarWidth = 5f;
            SKRect accentBarRect = new(rect.Left, rect.Top, rect.Left + accentBarWidth, rect.Bottom);

            canvas.Save();
            using (var clipPath = new SKPath()) {
                clipPath.AddRoundRect(rect, 4f, 4f);
                canvas.ClipPath(clipPath);
            }
            canvas.DrawRect(accentBarRect, accentPaint);
            canvas.Restore();

            canvas.DrawRoundRect(rect, 4f, 4f, borderPaint);

            string displayName = !string.IsNullOrWhiteSpace(instance.CustomDisplayName)
                ? instance.CustomDisplayName
                : (instance.IsScriptCustomized && !string.IsNullOrEmpty(instance.CustomMethodName)
                    ? instance.CustomMethodName
                    : (!string.IsNullOrWhiteSpace(instance.Definition?.Name)
                        ? instance.Definition.Name
                        : instance.GetActualMethodName()));

            canvas.DrawText(displayName, rect.MidX + (accentBarWidth / 2f), rect.MidY + 4f, SKTextAlign.Center, gFont, textPaint);

            if (instance.IsScriptCustomized) {
                float dotX = rect.Right - 6f;
                float dotY = rect.Top + 6f;
                float dotRadius = 3.5f;

                canvas.DrawCircle(dotX, dotY, dotRadius, modifiedIndicatorPaint);
                canvas.DrawCircle(dotX, dotY, dotRadius, modifiedIndicatorBorder);
            }

            int inputCount = GetFunctoidInputCount(instance);
            for (int i = 0; i < inputCount; i++) {
                float portY = GetFunctoidInputSlotY(instance, i);
                canvas.DrawCircle(absX, portY, 3.5f, portPaint);
                canvas.DrawCircle(absX, portY, 3.5f, portBorder);
            }

            canvas.DrawCircle(absX + instance.Width, instance.Y + (instance.Height / 2f), 3.5f, portPaint);
            canvas.DrawCircle(absX + instance.Width, instance.Y + (instance.Height / 2f), 3.5f, portBorder);
        }
    }

    private void RenderFunctoidToolPalette(SKCanvas canvas) {
        using var font = new SKFont(SKTypeface.Default, 11f);
        using var bodyPaint = new SKPaint { Color = new SKColor(240, 243, 248), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var headerPaint = new SKPaint { Color = new SKColor(52, 73, 94), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var actionBarPaint = new SKPaint { Color = new SKColor(44, 62, 80), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var borderPaint = new SKPaint { Color = new SKColor(44, 62, 80), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
        using var titleTextPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var actionTextPaint = new SKPaint { Color = new SKColor(200, 214, 229), IsAntialias = true };
        using var toggleTextPaint = new SKPaint { Color = SKColors.White, IsAntialias = true };

        using var iconStrokePaint = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
        using var iconFillPaint = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };

        SKColor saveIconColor = isCanvasDirty ? new SKColor(231, 76, 60) : new SKColor(52, 152, 219);
        using var saveIconStrokePaint = new SKPaint { Color = saveIconColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true };
        using var saveIconFillPaint = new SKPaint { Color = saveIconColor, Style = SKPaintStyle.Fill, IsAntialias = true };

        using var categoryBgPaint = new SKPaint { Color = new SKColor(215, 222, 233), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var categoryTextPaint = new SKPaint { Color = new SKColor(60, 70, 80), IsAntialias = true };
        using var itemBoxPaint = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var itemBorderPaint = new SKPaint { Color = new SKColor(195, 205, 215), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
        using var itemTextPaint = new SKPaint { Color = new SKColor(40, 40, 40), IsAntialias = true };

        renderedItemHitboxes.Clear();

        float currentHeight = isPaletteExpanded ? expandedPaletteHeight : PaletteHeaderHeight;
        paletteBounds = new SKRect(paletteBounds.Left, paletteBounds.Top, paletteBounds.Right, paletteBounds.Top + currentHeight);

        if (isPaletteExpanded) {
            canvas.DrawRoundRect(paletteBounds, 6f, 6f, bodyPaint);
        }

        var headerRect = new SKRect(paletteBounds.Left, paletteBounds.Top, paletteBounds.Right, paletteBounds.Top + PaletteHeaderHeight);
        canvas.DrawRoundRect(headerRect, 6f, 6f, headerPaint);

        float row1Height = 32f;
        var row2Rect = new SKRect(paletteBounds.Left, paletteBounds.Top + row1Height, paletteBounds.Right, paletteBounds.Top + PaletteHeaderHeight);
        canvas.DrawRect(row2Rect, actionBarPaint);

        canvas.DrawText("Functoid Toolbox", paletteBounds.Left + 12f, paletteBounds.Top + 21f, font, titleTextPaint);

        float currentButtonRightEdge = paletteBounds.Right - 12f;
        float row1CenterY = paletteBounds.Top + (row1Height / 2f);

        float toggleX = currentButtonRightEdge - 8f;
        string toggleGlyph = isPaletteExpanded ? "▲" : "▼";
        canvas.DrawText(toggleGlyph, toggleX, paletteBounds.Top + 22f, SKTextAlign.Center, font, toggleTextPaint);

        currentButtonRightEdge -= 28f;

        saveBtnRect = new SKRect(currentButtonRightEdge - 10f, row1CenterY - 10f, currentButtonRightEdge + 10f, row1CenterY + 10f);
        canvas.DrawRect(saveBtnRect, saveIconStrokePaint);
        canvas.DrawRect(new SKRect(currentButtonRightEdge - 5f, saveBtnRect.Top, currentButtonRightEdge + 5f, saveBtnRect.Top + 6f), saveIconFillPaint);
        canvas.DrawRect(new SKRect(currentButtonRightEdge - 4f, saveBtnRect.Bottom - 6f, currentButtonRightEdge + 4f, saveBtnRect.Bottom), saveIconStrokePaint);

        currentButtonRightEdge -= 32f;

        loadBtnRect = new SKRect(currentButtonRightEdge - 11f, row1CenterY - 8f, currentButtonRightEdge + 11f, row1CenterY + 8f);
        using (var folderPath = new SKPath()) {
            folderPath.MoveTo(loadBtnRect.Left, loadBtnRect.Bottom);
            folderPath.LineTo(loadBtnRect.Left, loadBtnRect.Top);
            folderPath.LineTo(loadBtnRect.Left + 7f, loadBtnRect.Top);
            folderPath.LineTo(loadBtnRect.Left + 11f, loadBtnRect.Top + 4f);
            folderPath.LineTo(loadBtnRect.Right, loadBtnRect.Top + 4f);
            folderPath.LineTo(loadBtnRect.Right, loadBtnRect.Bottom);
            folderPath.Close();
            canvas.DrawPath(folderPath, iconStrokePaint);
        }

        currentButtonRightEdge -= 32f;

        clearBtnRect = new SKRect(currentButtonRightEdge - 9f, row1CenterY - 9f, currentButtonRightEdge + 9f, row1CenterY + 9f);
        canvas.DrawRect(new SKRect(clearBtnRect.Left + 2f, clearBtnRect.Top + 4f, clearBtnRect.Right - 2f, clearBtnRect.Bottom), iconStrokePaint);
        canvas.DrawLine(clearBtnRect.Left, clearBtnRect.Top + 3f, clearBtnRect.Right, clearBtnRect.Top + 3f, iconStrokePaint);
        canvas.DrawRect(new SKRect(currentButtonRightEdge - 3f, clearBtnRect.Top, currentButtonRightEdge + 3f, clearBtnRect.Top + 3f), iconStrokePaint);

        currentButtonRightEdge -= 28f;
        toolboxHelpRect = new SKRect(currentButtonRightEdge - 9f, row1CenterY - 9f, currentButtonRightEdge + 9f, row1CenterY + 9f);
        using (var helpBg = new SKPaint { Color = new SKColor(210, 220, 235), Style = SKPaintStyle.Fill, IsAntialias = true })
        using (var helpBorder = new SKPaint { Color = new SKColor(150, 165, 185), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true })
        using (var helpFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 11f))
        using (var helpText = new SKPaint { Color = new SKColor(40, 50, 70), IsAntialias = true }) {
            HelpNotePopup.DrawHelpButton(canvas, toolboxHelpRect, helpBg, helpBorder, helpFont, helpText);
        }

        if (isPaletteExpanded) {
            float row2CenterY = paletteBounds.Top + row1Height + (row1Height / 2f);
            float row2LeftX = paletteBounds.Left + 12f;

            executeXsltBtnRect = new SKRect(row2LeftX, row2CenterY - 9f, row2LeftX + 18f, row2CenterY + 9f);
            float gearCenterX = executeXsltBtnRect.MidX;

            canvas.DrawCircle(gearCenterX, row2CenterY, 4f, iconStrokePaint);
            for (int i = 0; i < 8; i++) {
                canvas.Save();
                canvas.RotateDegrees(i * 45f, gearCenterX, row2CenterY);
                canvas.DrawRect(new SKRect(gearCenterX - 1.5f, row2CenterY - 9f, gearCenterX + 1.5f, row2CenterY - 6f), iconFillPaint);
                canvas.Restore();
            }

            float xsltBtnWidth = 24f;
            float xsltBtnHeight = 20f;
            xsltFileEllipsisRect = new SKRect(paletteBounds.Right - xsltBtnWidth - 12f, row2CenterY - (xsltBtnHeight / 2f), paletteBounds.Right - 12f, row2CenterY + (xsltBtnHeight / 2f));

            float checkboxWidth = 14f;
            float checkboxHeight = 14f;
            showOutputCheckboxRect = new SKRect(xsltFileEllipsisRect.Left - 115f, row2CenterY - (checkboxHeight / 2f), xsltFileEllipsisRect.Left - 115f + checkboxWidth, row2CenterY - (checkboxHeight / 2f) + checkboxHeight);

            using var boxBgPaint = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
            using var boxBorderPaint = new SKPaint { Color = new SKColor(160, 175, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
            using var checkPaint = new SKPaint { Color = new SKColor(40, 50, 70), Style = SKPaintStyle.Stroke, StrokeWidth = 2f, IsAntialias = true };
            using var labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 11f);
            using var labelTextPaint = new SKPaint { Color = new SKColor(200, 214, 229), IsAntialias = true };

            canvas.DrawRoundRect(showOutputCheckboxRect, 2f, 2f, boxBgPaint);
            canvas.DrawRoundRect(showOutputCheckboxRect, 2f, 2f, boxBorderPaint);

            if (showOutputChecked) {
                canvas.DrawLine(showOutputCheckboxRect.Left + 3f, showOutputCheckboxRect.MidY, showOutputCheckboxRect.Left + 6f, showOutputCheckboxRect.Bottom - 3f, checkPaint);
                canvas.DrawLine(showOutputCheckboxRect.Left + 6f, showOutputCheckboxRect.Bottom - 3f, showOutputCheckboxRect.Right - 2f, showOutputCheckboxRect.Top + 3f, checkPaint);
            }

            canvas.DrawText("Show output", showOutputCheckboxRect.Right + 6f, row2CenterY + 4f, labelFont, labelTextPaint);

            using (var btnBg = new SKPaint { Color = new SKColor(210, 220, 235), Style = SKPaintStyle.Fill, IsAntialias = true })
            using (var btnBorder = new SKPaint { Color = new SKColor(160, 175, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true })
            using (var btnFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 12f))
            using (var btnTextPaint = new SKPaint { Color = new SKColor(40, 50, 70), IsAntialias = true }) {
                canvas.DrawRoundRect(xsltFileEllipsisRect, 3f, 3f, btnBg);
                canvas.DrawRoundRect(xsltFileEllipsisRect, 3f, 3f, btnBorder);
                canvas.DrawText("...", xsltFileEllipsisRect.MidX, xsltFileEllipsisRect.MidY + 4f, SKTextAlign.Center, btnFont, btnTextPaint);
            }

            string xsltFileName = !string.IsNullOrWhiteSpace(MainForm.XsltPath) ? Path.GetFileName(MainForm.XsltPath) : "Transform.xslt";
            string executeText = $"Execute ({xsltFileName})";
            SKRect textClipRect = new SKRect(executeXsltBtnRect.Right + 8f, paletteBounds.Top + row1Height, showOutputCheckboxRect.Left - 8f, paletteBounds.Top + (row1Height * 2f));

            canvas.Save();
            canvas.ClipRect(textClipRect);
            canvas.DrawText(executeText, executeXsltBtnRect.Right + 8f, row2CenterY + 4f, font, actionTextPaint);
            canvas.Restore();
        }

        if (isPaletteExpanded) {
            float itemWidth = paletteBounds.Width - 16f;
            float viewableHeight = paletteBounds.Height - PaletteHeaderHeight - 12f;

            maxToolboxContentHeight = CalculateTotalToolboxContentHeight();
            bool needsScrollbar = maxToolboxContentHeight > viewableHeight;
            float usableItemWidth = needsScrollbar ? itemWidth - 12f : itemWidth;

            float leftPadding = paletteBounds.Left + 8f;
            float itemHeight = 24f;
            float categoryHeaderHeight = 22f;

            canvas.Save();
            SKRect contentClipArea = new SKRect(paletteBounds.Left + 2f, paletteBounds.Top + PaletteHeaderHeight + 2f, paletteBounds.Right - 2f, paletteBounds.Bottom - 4f);
            canvas.ClipRect(contentClipArea);

            float startYPosition = paletteBounds.Top + PaletteHeaderHeight + 8f;
            float virtualTrackingY = startYPosition + toolboxVirtualScrollY;

            foreach (var category in FunctoidCategories) {
                SKRect catHeaderRect = new(leftPadding, virtualTrackingY, leftPadding + usableItemWidth, virtualTrackingY + categoryHeaderHeight);
                category.LastRenderedHeaderBounds = catHeaderRect;

                if (catHeaderRect.Bottom > contentClipArea.Top && catHeaderRect.Top < contentClipArea.Bottom) {
                    canvas.DrawRoundRect(catHeaderRect, 3f, 3f, categoryBgPaint);
                    string arrowToken = category.IsExpanded ? "▼ " : "► ";
                    canvas.DrawText($"{arrowToken}{category.Name.ToUpper()}", catHeaderRect.Left + 8f, catHeaderRect.Top + 15f, font, categoryTextPaint);
                }

                virtualTrackingY += categoryHeaderHeight + 4f;

                if (category.IsExpanded) {
                    foreach (var functoid in AvailableFunctoids) {
                        if (functoid.CategoryId != category.Id) continue;

                        SKRect rowRect = new(leftPadding + 6f, virtualTrackingY, leftPadding + usableItemWidth - 6f, virtualTrackingY + itemHeight);
                        renderedItemHitboxes[functoid] = rowRect;

                        if (rowRect.Bottom > contentClipArea.Top && rowRect.Top < contentClipArea.Bottom) {
                            canvas.DrawRoundRect(rowRect, 3f, 3f, itemBoxPaint);
                            canvas.DrawRoundRect(rowRect, 3f, 3f, itemBorderPaint);

                            using var dotPaint = new SKPaint { Color = GetCategoryColor(category.Color), Style = SKPaintStyle.Fill, IsAntialias = true };
                            canvas.DrawCircle(rowRect.Left + 12f, rowRect.MidY, 4f, dotPaint);
                            canvas.DrawText(functoid.Name, rowRect.Left + 24f, rowRect.Top + 16f, font, itemTextPaint);
                        }

                        virtualTrackingY += itemHeight + 4f;
                    }
                }
                virtualTrackingY += 6f;
            }

            canvas.Restore();

            if (needsScrollbar) {
                float scrollbarWidth = 5f;
                float trackLeft = paletteBounds.Right - scrollbarWidth - 6f;
                float trackTop = paletteBounds.Top + PaletteHeaderHeight + 6f;
                float trackHeight = viewableHeight;

                float viewRatio = trackHeight / maxToolboxContentHeight;
                float thumbHeight = Math.Max(25f, trackHeight * viewRatio);

                float scrollMaxVirtual = maxToolboxContentHeight - trackHeight;
                float scrollPercent = scrollMaxVirtual <= 0 ? 0 : (-toolboxVirtualScrollY / scrollMaxVirtual);
                float thumbTop = trackTop + ((trackHeight - thumbHeight) * scrollPercent);

                using var trackPaint = new SKPaint { Color = new SKColor(220, 225, 235, 120), Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(trackLeft, trackTop, trackLeft + scrollbarWidth, trackTop + trackHeight), 2.5f, 2.5f, trackPaint);

                using var thumbPaint = new SKPaint { Color = new SKColor(150, 165, 180, 200), Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(trackLeft, thumbTop, trackLeft + scrollbarWidth, thumbTop + thumbHeight), 2.5f, 2.5f, thumbPaint);
            }
        }

        canvas.DrawRoundRect(paletteBounds, 6f, 6f, borderPaint);
    }

    private void RenderMapConnections(SKCanvas canvas) {
        if (Connections == null) return;

        using var wirePaint = new SKPaint {
            Color = new SKColor(46, 204, 113),
            StrokeWidth = 2f,
            Style = SKPaintStyle.Stroke,
            IsAntialias = true
        };

        SKPath? selectedPath = null;
        SKPoint selectedStart = SKPoint.Empty;
        SKPoint selectedEnd = SKPoint.Empty;

        foreach (var conn in Connections) {
            SKPoint startPt = GetSourceEndpointLocation(conn.Source);
            SKPoint endPt = GetTargetEndpointLocation(conn.Target);

            if (startPt.IsEmpty || endPt.IsEmpty) continue;

            var path = new SKPath();
            path.MoveTo(startPt.X, startPt.Y);

            float deltaX = Math.Abs(endPt.X - startPt.X);
            float controlOffset = Math.Max(30f, deltaX * 0.5f);

            path.CubicTo(
                startPt.X + controlOffset, startPt.Y,
                endPt.X - controlOffset, endPt.Y,
                endPt.X, endPt.Y
            );

            if (ReferenceEquals(conn, selectedConnection)) {
                selectedPath = path;
                selectedStart = startPt;
                selectedEnd = endPt;
            } else {
                canvas.DrawPath(path, wirePaint);
                path.Dispose();
            }
        }

        if (selectedPath != null) {
            using (selectedPath)
            using (var glowPaint = new SKPaint {
                Color = new SKColor(255, 165, 0, 95),
                StrokeWidth = 7f,
                Style = SKPaintStyle.Stroke,
                IsAntialias = true
            })
            using (var highlightPaint = new SKPaint {
                Color = new SKColor(255, 140, 0),
                StrokeWidth = 3.5f,
                Style = SKPaintStyle.Stroke,
                IsAntialias = true
            })
            using (var dotPaint = new SKPaint {
                Color = new SKColor(255, 140, 0),
                Style = SKPaintStyle.Fill,
                IsAntialias = true
            }) {
                canvas.DrawPath(selectedPath, glowPaint);
                canvas.DrawPath(selectedPath, highlightPaint);
                canvas.DrawCircle(selectedStart.X, selectedStart.Y, 4.5f, dotPaint);
                canvas.DrawCircle(selectedEnd.X, selectedEnd.Y, 4.5f, dotPaint);
            }
        }
    }

    #endregion Paint and Render methods

    private static SKColor GetCategoryColor(string colorName) {
        if (string.IsNullOrEmpty(colorName)) return SKColors.LightGray;
        System.Drawing.Color systemColor = System.Drawing.Color.FromName(colorName);
        if (systemColor.IsKnownColor) {
            return new SKColor(systemColor.R, systemColor.G, systemColor.B, systemColor.A);
        }
        return SKColors.LightGray;
    }

    private SKColor GetFunctoidCategoryColor(FunctoidInstance instance) {
        if (instance?.Definition == null || FunctoidCategories == null) return new SKColor(220, 225, 230);
        var category = FunctoidCategories.FirstOrDefault(c => c.Id == instance.Definition.CategoryId);
        if (category == null || string.IsNullOrWhiteSpace(category.Color)) return new SKColor(220, 225, 230);
        System.Drawing.Color systemColor = System.Drawing.Color.FromName(category.Color);
        return systemColor.IsKnownColor ? new SKColor(systemColor.R, systemColor.G, systemColor.B, systemColor.A) : new SKColor(220, 225, 230);
    }

    private MappingConnection? FindConnectionAtPosition(float mouseX, float mouseY, float maxDistance = 12f) {
        if (Connections == null) return null;

        foreach (var conn in Connections) {
            if (conn == null || conn.Source == null || conn.Target == null) continue;

            SKPoint startPt = GetSourceEndpointLocation(conn.Source);
            SKPoint endPt = GetTargetEndpointLocation(conn.Target);

            if (startPt.IsEmpty || endPt.IsEmpty) continue;

            float startX = startPt.X, startY = startPt.Y;
            float endX = endPt.X, endY = endPt.Y;

            float controlOffset = Math.Max(30f, Math.Abs(endX - startX) * 0.5f);
            float cp1X = startX + controlOffset, cp1Y = startY;
            float cp2X = endX - controlOffset, cp2Y = endY;

            float linearLength = (float)Math.Sqrt(Math.Pow(endX - startX, 2) + Math.Pow(endY - startY, 2));
            int samples = Math.Clamp((int)(linearLength / 8f), 20, 100);

            for (int i = 0; i <= samples; i++) {
                float t = i / (float)samples;
                float mt = 1f - t;
                float f0 = mt * mt * mt;
                float f1 = 3f * mt * mt * t;
                float f2 = 3f * mt * t * t;
                float f3 = t * t * t;

                float ptX = (f0 * startX) + (f1 * cp1X) + (f2 * cp2X) + (f3 * endX);
                float ptY = (f0 * startY) + (f1 * cp1Y) + (f2 * cp2Y) + (f3 * endY);

                float dx = mouseX - ptX;
                float dy = mouseY - ptY;
                if ((float)Math.Sqrt(dx * dx + dy * dy) <= maxDistance) {
                    return conn;
                }
            }
        }
        return null;
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        lastMousePos = new PointF(e.X, e.Y);
        this.Focus();
        float centerLeft = leftTreeWidth;
        float centerRight = Width - rightTreeWidth;

        switch (e.Button) {
            case MouseButtons.Left:
                // Tool Palette Overlay Intercept
                if (paletteBounds.Contains(e.X, e.Y)) {
                    ProcessLeftClickToolPalette(e);
                    return;
                }

                // Canvas Functoids Intercept
                if (e.X > centerLeft && e.X < centerRight) {
                    if (ProcessLeftClickCanvasFunctoids(e, centerLeft)) return;
                }

                // UI Layout Splitters Intercept
                if (ProcessLeftClickLayoutSplitters(e, centerLeft, centerRight)) return;

                // Canvas Wire Selection Intercept
                ProcessLeftClickWireSelection(e);
                break;

            case MouseButtons.Right:
                if (paletteBounds.Contains(e.X, e.Y)) return;

                if (e.X > centerLeft && e.X < centerRight) {
                    if (ProcessRightClickCanvasFunctoids(e, centerLeft)) return;
                }

                ProcessRightClickWireSelection(e);
                break;
        }
    }

    private void ProcessLeftClickToolPalette(MouseEventArgs e) {
        var headerRect = new SKRect(paletteBounds.Left, paletteBounds.Top, paletteBounds.Right, paletteBounds.Top + PaletteHeaderHeight);

        if (headerRect.Contains(e.X, e.Y)) {
            if (xsltFileEllipsisRect.Contains(e.X, e.Y)) {
                using var ofd = new OpenFileDialog { Filter = "XSLT Files (*.xslt;*.xsl)|*.xslt;*.xsl|All Files (*.*)|*.*", Title = "Select XSLT Stylesheet File" };
                if (ofd.ShowDialog() == DialogResult.OK) {
                    MainForm.XsltPath = ofd.FileName;
                    RehydrateFromXslt(ofd.FileName);
                    Invalidate();
                }
                return;
            }

            switch (e.Location) {
                case var loc when showOutputCheckboxRect.Contains(loc.X, loc.Y):
                    showOutputChecked = !showOutputChecked;
                    Invalidate();
                    return;

                case var loc when executeXsltBtnRect.Contains(loc.X, loc.Y):
                    BtnExecuteTransform_Click(this, EventArgs.Empty);
                    return;

                case var loc when toolboxHelpRect.Contains(loc.X, loc.Y):
                    HelpNotePopup.ShowHelp(
                        this,
                        toolboxHelpRect,
                        "Mapping Canvas & Toolbox",
                        "Drag functoids from this toolbox onto the center canvas to transform, format, or combine values between Source and Destination.\r\n\r\n" +
                        "• Double-click or right-click any canvas functoid to view or edit its C# script; changes apply immediately to the current XSLT.\r\n" +
                        "• Customize the toolbox by editing BuiltInFunctoids.xml to add or modify functoid definitions.\r\n" +
                        "• Use Save / Load to export or reopen mapping projects, and Execute to compile the XSLT and preview the output.\r\n"+
                        "• Click on field label to swap placement edge"
                        );
                    return;

                case var loc when clearBtnRect.Contains(loc.X, loc.Y):
                    if (MessageBox.Show("Are you sure you want to completely clear the canvas?", "Clear Canvas", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes) {
                        ResetCanvasState();
                    }
                    return;

                case var loc when saveBtnRect.Contains(loc.X, loc.Y):
                    string buildXsltPath(string src, string dest) => Path.Combine(Path.GetDirectoryName(dest) ?? string.Empty, $"{Path.GetFileNameWithoutExtension(src)}_{Path.GetFileNameWithoutExtension(dest)}.xslt");
                    MainForm.XsltPath = buildXsltPath(MainForm.SourcePath, MainForm.DestinationPath);

                    using (var sfd = new SaveFileDialog { Filter = "Mapping Files (*.xslt)|*.xslt", DefaultExt = "xslt", AddExtension = true, Title = "Save Mapping Project & Schemas", FileName = MainForm.XsltPath }) {
                        if (sfd.ShowDialog() == DialogResult.OK) {
                            SaveWorkspaceToFile(sfd.FileName);
                            MainForm.LogSink?.Invoke($"Saved Mapping XSLT: {sfd.FileName}", "INFO", nameof(ProcessLeftClickToolPalette));
                            isCanvasDirty = false;
                            Invalidate();
                        }
                    }
                    return;

                case var loc when loadBtnRect.Contains(loc.X, loc.Y):
                    using (var ofd = new OpenFileDialog { Filter = "XML & XSLT Files (*.xml;*.xslt;*.xsl)|*.xml;*.xslt;*.xsl|All Files (*.*)|*.*", Title = "Load Mapping Schema" }) {
                        if (ofd.ShowDialog() == DialogResult.OK) {
                            MainForm.XsltPath = ofd.FileName;
                            MainForm.LogSink?.Invoke($"Loaded mapping project: {ofd.FileName}", "INFO", nameof(ProcessLeftClickToolPalette));
                            LoadConfiguration(File.ReadAllText(ofd.FileName));
                            isCanvasDirty = false;
                            Invalidate();
                        }
                    }
                    return;

                case var loc when loc.X > paletteBounds.Right - 28f:
                    isPaletteExpanded = !isPaletteExpanded;
                    SyncPaletteOverlayBounds();
                    Invalidate();
                    return;

                default:
                    isDraggingPalette = true;
                    paletteDragOffset = new PointF(e.X - paletteBounds.Left, e.Y - paletteBounds.Top);
                    Capture = true;
                    return;
            }
        }

        if (isPaletteExpanded) {
            float viewableHeight = paletteBounds.Height - PaletteHeaderHeight - 12f;

            if (maxToolboxContentHeight > viewableHeight) {
                float scrollbarWidth = 5f;
                float trackLeft = paletteBounds.Right - scrollbarWidth - 6f;
                float trackTop = paletteBounds.Top + PaletteHeaderHeight + 6f;
                SKRect scrollHitRect = new SKRect(trackLeft - 4f, trackTop, paletteBounds.Right, trackTop + viewableHeight);
                if (scrollHitRect.Contains(e.X, e.Y)) {
                    isDraggingToolboxScrollbar = true;
                    toolboxScrollbarDragStartY = e.Y;
                    toolboxScrollbarDragStartScrollY = toolboxVirtualScrollY;
                    Capture = true;
                    return;
                }
            }

            foreach (var category in FunctoidCategories) {
                if (category.LastRenderedHeaderBounds.Contains(e.X, e.Y)) {
                    category.IsExpanded = !category.IsExpanded;
                    maxToolboxContentHeight = CalculateTotalToolboxContentHeight();
                    float minScrollY = -(maxToolboxContentHeight - viewableHeight);
                    if (minScrollY > 0) minScrollY = 0;
                    toolboxVirtualScrollY = Math.Clamp(toolboxVirtualScrollY, minScrollY, 0f);
                    Invalidate();
                    return;
                }
            }

            foreach (var itemEntry in renderedItemHitboxes) {
                if (itemEntry.Value.Contains(e.X, e.Y)) {
                    draggingPaletteFunctoid = itemEntry.Key;
                    paletteItemDragOffset = new PointF(55f, 18f);
                    Capture = true;
                    Invalidate();
                    return;
                }
            }
        }
    }

    private bool ProcessLeftClickCanvasFunctoids(MouseEventArgs e, float centerLeft) {
        for (int i = ActiveFunctoids.Count - 1; i >= 0; i--) {
            var instance = ActiveFunctoids[i];
            float absoluteX = centerLeft + instance.X;
            SKRect itemRect = new(absoluteX, instance.Y, absoluteX + instance.Width, instance.Y + instance.Height);

            if (itemRect.Contains(e.X, e.Y)) {
                if (e.X > itemRect.MidX) {
                    dragSource = new ConnectionEndpoint {
                        Type = ConnectionEndpointType.Functoid,
                        FunctoidInstanceId = instance.Id
                    };
                    currentDragPoint = new PointF(itemRect.Right, itemRect.MidY);
                } else {
                    draggingCanvasInstance = instance;
                    canvasInstanceDragOffset = new PointF(e.X - absoluteX, e.Y - instance.Y);
                }
                Capture = true;
                Invalidate();
                return true;
            }
        }
        return false;
    }

    private bool ProcessLeftClickLayoutSplitters(MouseEventArgs e, float centerLeft, float centerRight) {
        if (Math.Abs(e.X - centerLeft) < SplitterWidth) {
            isResizingLeft = true;
            Capture = true;
            return true;
        }
        if (Math.Abs(e.X - centerRight) < SplitterWidth) {
            isResizingRight = true;
            Capture = true;
            return true;
        }
        return false;
    }

    private void ProcessLeftClickWireSelection(MouseEventArgs e) {
        var leftHitConnection = FindConnectionAtPosition(e.X, e.Y);
        if (leftHitConnection != selectedConnection) {
            SetSelectedConnection(leftHitConnection);
        }
    }

    private bool ProcessRightClickCanvasFunctoids(MouseEventArgs e, float centerLeft) {
        for (int i = ActiveFunctoids.Count - 1; i >= 0; i--) {
            var instance = ActiveFunctoids[i];
            float absoluteX = centerLeft + instance.X;
            SKRect itemRect = new(absoluteX, instance.Y, absoluteX + instance.Width, instance.Y + instance.Height);

            if (itemRect.Contains(e.X, e.Y)) {
                contextTargetInstance = instance;
                functoidContextMenu.Show(this, e.Location);
                return true;
            }
        }
        return false;
    }

    private void ProcessRightClickWireSelection(MouseEventArgs e) {
        var rightHitConnection = FindConnectionAtPosition(e.X, e.Y);
        if (rightHitConnection != null) {
            contextTargetConnection = rightHitConnection;
            SetSelectedConnection(rightHitConnection);
            connectionContextMenu?.Show(this, e.Location);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Delete) {
            if (selectedCanvasInstance != null) {
                RemoveFunctoidAndConnections(selectedCanvasInstance);
                e.Handled = true;
                return;
            }

            if (selectedConnection != null) {
                RemoveConnection(selectedConnection);
                e.Handled = true;
                return;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e) {
        lastMousePos = new PointF(e.X, e.Y);
        float centerLeft = leftTreeWidth;
        float centerRight = Width - rightTreeWidth;

        if (draggingCanvasInstance != null) {
            float proposedCanvasX = (e.X - centerLeft) - canvasInstanceDragOffset.X;
            float proposedCanvasY = e.Y - canvasInstanceDragOffset.Y;

            float maxCanvasWidth = centerRight - centerLeft;
            if (proposedCanvasX < 0) proposedCanvasX = 0;
            if (proposedCanvasX + draggingCanvasInstance.Width > maxCanvasWidth) proposedCanvasX = maxCanvasWidth - draggingCanvasInstance.Width;

            if (proposedCanvasY < 0) proposedCanvasY = 0;
            if (proposedCanvasY + draggingCanvasInstance.Height > Height) proposedCanvasY = Height - draggingCanvasInstance.Height;

            draggingCanvasInstance.X = proposedCanvasX;
            draggingCanvasInstance.Y = proposedCanvasY;
            Invalidate();
            return;
        }

        if (draggingPaletteFunctoid != null || dragSource != null) {
            Invalidate();
            return;
        }

        if (isDraggingToolboxScrollbar) {
            float viewableHeight = paletteBounds.Height - PaletteHeaderHeight - 12f;
            float updatedScrollY = ComputeDragScrollY(
                toolboxVirtualScrollY,
                toolboxScrollbarDragStartScrollY,
                toolboxScrollbarDragStartY,
                e.Y,
                viewableHeight,
                maxToolboxContentHeight);
            if (updatedScrollY != toolboxVirtualScrollY) {
                toolboxVirtualScrollY = updatedScrollY;
                Invalidate();
            }
            return;
        }

        if (isDraggingPalette) {
            Cursor = Cursors.SizeAll;
            float width = paletteBounds.Width;
            float height = paletteBounds.Height;
            float newLeft = e.X - paletteDragOffset.X;
            float newTop = e.Y - paletteDragOffset.Y;

            paletteBounds = new SKRect(newLeft, newTop, newLeft + width, newTop + height);
            SyncPaletteOverlayBounds();
            Invalidate();
            return;
        }

        if (isResizingLeft) {
            float maxLeftWidth = Math.Max(150f, (Width - rightTreeWidth) - 40f);
            leftTreeWidth = Math.Clamp(e.X, 150f, maxLeftWidth);

            float minPaletteLeft = leftTreeWidth + SplitterWidth + 4f;
            if (paletteBounds.Left < minPaletteLeft) {
                float paletteWidth = paletteBounds.Width;
                float paletteHeight = paletteBounds.Height;
                paletteBounds = new SKRect(
                    minPaletteLeft,
                    paletteBounds.Top,
                    minPaletteLeft + paletteWidth,
                    paletteBounds.Top + paletteHeight);
            }

            PerformLayout();
            SyncPaletteOverlayBounds();
            Invalidate();
            return;
        } else if (isResizingRight) {
            rightTreeWidth = Math.Max(150f, Width - e.X);
            PerformLayout();
            Invalidate();
            return;
        }

        var headerRect = new SKRect(paletteBounds.Left, paletteBounds.Top, paletteBounds.Right, paletteBounds.Top + PaletteHeaderHeight);
        if (headerRect.Contains(e.X, e.Y)) {
            if (clearBtnRect.Contains(e.X, e.Y) || loadBtnRect.Contains(e.X, e.Y) || saveBtnRect.Contains(e.X, e.Y) || e.X > paletteBounds.Right - 28f) {
                Cursor = Cursors.Default;
            } else {
                Cursor = Cursors.SizeAll;
            }
        } else if (Math.Abs(e.X - leftTreeWidth) < SplitterWidth || Math.Abs(e.X - (Width - rightTreeWidth)) < SplitterWidth) {
            Cursor = Cursors.VSplit;
        } else {
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e) {
        float centerLeft = leftTreeWidth;
        float centerRight = Width - rightTreeWidth;

        if (draggingPaletteFunctoid != null) {
            if (e.X > centerLeft && e.X < centerRight) {
                float localX = (e.X - centerLeft) - paletteItemDragOffset.X;
                float localY = e.Y - paletteItemDragOffset.Y;

                if (localX < 0) localX = 0;
                if (localX + 110f > (centerRight - centerLeft)) localX = (centerRight - centerLeft) - 110f;
                if (localY < 0) localY = 0;
                if (localY + 36f > Height) localY = Height - 36f;

                string defaultMethodName = ExtractMethodNameFromTemplate(
                    draggingPaletteFunctoid.ScriptTemplate,
                    draggingPaletteFunctoid.Name
                );

                if (draggingPaletteFunctoid.InputParametersCount <= 1 && !string.IsNullOrWhiteSpace(draggingPaletteFunctoid.ScriptTemplate)) {
                    var constraints = FunctoidAnalyzer.AnalyzeTemplate(draggingPaletteFunctoid.ScriptTemplate);
                    draggingPaletteFunctoid.InputParametersCount = constraints.InitialSlots;
                }

                var newInstance = new FunctoidInstance {
                    Id = Guid.NewGuid(),
                    X = localX,
                    Y = localY,
                    Width = 110f,
                    Height = 36f,
                    Definition = draggingPaletteFunctoid.Clone(),
                    CustomScriptBody = draggingPaletteFunctoid.ScriptTemplate?.Trim(),
                    CustomMethodName = defaultMethodName
                };

                ActiveFunctoids.Add(newInstance);
            }

            draggingPaletteFunctoid = null;
            Capture = false;
            Invalidate();
            return;
        }

        if (dragSource != null) {
            ConnectionEndpoint? dragTarget = null;

            if (e.X >= centerRight && e.X <= Width && DestinationRoot != null) {
                Point clientPoint = DestinationPanelControl.PointToClient(this.PointToScreen(new Point((int)e.X, (int)e.Y)));
                string? matchedPath = DestinationPanelControl?.HitTestNodePath(clientPoint.Y);

                if (!string.IsNullOrEmpty(matchedPath)) {
                    dragTarget = new ConnectionEndpoint {
                        Type = ConnectionEndpointType.DestinationNode,
                        NodePath = matchedPath,
                        InputIndex = 0
                    };
                }
            } else if (e.X > centerLeft && e.X < centerRight) {
                foreach (var instance in ActiveFunctoids) {
                    float absoluteX = centerLeft + instance.X;
                    SKRect itemRect = new(absoluteX, instance.Y, absoluteX + instance.Width, instance.Y + instance.Height);

                    if (itemRect.Contains(e.X, e.Y) && e.X <= itemRect.MidX) {
                        int maxParams = GetFunctoidInputCount(instance);
                        int safeMaxParams = maxParams > 0 ? maxParams : 1;
                        float relativeY = e.Y - instance.Y;
                        float sectorHeight = instance.Height / safeMaxParams;
                        int calculatedSlotIndex = (int)(relativeY / sectorHeight);

                        if (calculatedSlotIndex < 0) calculatedSlotIndex = 0;
                        if (calculatedSlotIndex >= safeMaxParams) calculatedSlotIndex = safeMaxParams - 1;

                        dragTarget = new ConnectionEndpoint {
                            Type = ConnectionEndpointType.Functoid,
                            FunctoidInstanceId = instance.Id,
                            NodePath = string.Empty,
                            InputIndex = calculatedSlotIndex
                        };
                        break;
                    }
                }
            }

            if (dragTarget != null) {
                bool isSelfLoop = dragSource.Type == ConnectionEndpointType.Functoid &&
                                dragTarget.Type == ConnectionEndpointType.Functoid &&
                                dragSource.FunctoidInstanceId == dragTarget.FunctoidInstanceId;

                if (!isSelfLoop) {
                    if (this.Connections != null) {
                        var duplicateWire = this.Connections.FirstOrDefault(c =>
                            c.Target != null &&
                            c.Target.Type == dragTarget.Type &&
                            (dragTarget.Type == ConnectionEndpointType.Functoid
                                ? (c.Target.FunctoidInstanceId == dragTarget.FunctoidInstanceId && c.Target.InputIndex == dragTarget.InputIndex)
                                : (c.Target.NodePath == dragTarget.NodePath))
                        );

                        if (duplicateWire != null) {
                            this.Connections.Remove(duplicateWire);
                        }
                    }

                    Connections?.Add(new MappingConnection {
                        Source = dragSource,
                        Target = dragTarget
                    });
                    if (dragTarget.Type == ConnectionEndpointType.DestinationNode && !string.IsNullOrEmpty(dragTarget.NodePath)) {
                        if (DestinationPanelControl?.GetNodeConstant(dragTarget.NodePath) != null) {
                            DestinationPanelControl.SetNodeConstant(dragTarget.NodePath, null);
                            DestinationPanelControl.UpdateDestinationXmlConstant(dragTarget.NodePath, null);
                        }
                    }
                }
            }

            dragSource = null;
            SourcePanelControl?.SetDraggingNodePath(null);
            Capture = false;
            Invalidate();
        }

        draggingCanvasInstance = null;
        isDraggingPalette = false;
        isDraggingToolboxScrollbar = false;
        isResizingLeft = false;
        isResizingRight = false;
    }

    internal static float ComputeDragScrollY(
        float currentScrollY,
        float dragStartScrollY,
        float dragStartY,
        float mouseY,
        float trackHeight,
        float maxContentHeight) {
        float scrollMaxVirtual = maxContentHeight - trackHeight;
        if (trackHeight <= 0f || scrollMaxVirtual <= 0f) return currentScrollY;

        float viewRatio = trackHeight / maxContentHeight;
        float thumbHeight = Math.Max(25f, trackHeight * viewRatio);
        float scrollableTrack = trackHeight - thumbHeight;
        if (scrollableTrack <= 0f) return currentScrollY;

        float deltaY = mouseY - dragStartY;
        float ratio = scrollMaxVirtual / scrollableTrack;
        return Math.Clamp(dragStartScrollY - (deltaY * ratio), -scrollMaxVirtual, 0f);
    }

    internal static bool IsTreeCollapsed(SchemaNode? root) {
        if (root?.Children == null) return true;
        foreach (var child in root.Children) {
            if (HasAnyExpandedNode(child)) return false;
        }
        return true;
    }

    private static bool HasAnyExpandedNode(SchemaNode node) {
        if (node.Children != null && node.Children.Count > 0) {
            if (node.IsExpanded) return true;
            foreach (var child in node.Children) {
                if (HasAnyExpandedNode(child)) return true;
            }
        }
        return false;
    }

    internal static void ToggleTreeCollapse(SchemaNode? root) {
        if (root == null) return;
        bool expand = IsTreeCollapsed(root);
        root.IsExpanded = true;
        if (root.Children != null) {
            foreach (var child in root.Children) {
                SetExpandedRecursive(child, expand);
            }
        }
    }

    private static void SetExpandedRecursive(SchemaNode node, bool isExpanded) {
        if (node.Children != null && node.Children.Count > 0) {
            node.IsExpanded = isExpanded;
            foreach (var child in node.Children) {
                SetExpandedRecursive(child, isExpanded);
            }
        }
    }

    internal static void DrawCollapseTreeIcon(SKCanvas canvas, SKRect rect, SKPaint strokePaint, bool isCollapsed) {
        float cx = rect.MidX;
        float cy = rect.MidY;
        using var path = new SKPath();
        if (isCollapsed) {
            // Top chevron pointing up-outward
            path.MoveTo(cx - 4.5f, cy - 1.5f);
            path.LineTo(cx, cy - 5f);
            path.LineTo(cx + 4.5f, cy - 1.5f);
            // Bottom chevron pointing down-outward
            path.MoveTo(cx - 4.5f, cy + 1.5f);
            path.LineTo(cx, cy + 5f);
            path.LineTo(cx + 4.5f, cy + 1.5f);
        } else {
            // Top chevron pointing down-inward
            path.MoveTo(cx - 4.5f, cy - 5f);
            path.LineTo(cx, cy - 1.5f);
            path.LineTo(cx + 4.5f, cy - 5f);
            // Bottom chevron pointing up-inward
            path.MoveTo(cx - 4.5f, cy + 5f);
            path.LineTo(cx, cy + 1.5f);
            path.LineTo(cx + 4.5f, cy + 5f);
        }
        canvas.DrawPath(path, strokePaint);
    }

    internal static float PopulateNodeYCache(SchemaNode? root, Dictionary<string, float> cache) {
        cache.Clear();
        if (root == null) return 0f;
        float currentY = 0f;
        return PopulateNodeYCacheRecursive(root, cache, ref currentY, string.Empty);
    }

    private static float PopulateNodeYCacheRecursive(
        SchemaNode node,
        Dictionary<string, float> cache,
        ref float currentY,
        string parentPath) {
        const float nodeHeight = 22f;
        float totalBranchHeight = nodeHeight + 4f;

        string currentPath = string.IsNullOrEmpty(parentPath) ? node.Name : $"{parentPath}/{node.Name}";
        float contentCenterY = currentY + (nodeHeight / 2f);
        node.LastRenderedY = contentCenterY;
        node.LastRenderedHeight = nodeHeight;
        cache[currentPath] = contentCenterY;

        currentY += nodeHeight + 4f;

        if (node.IsExpanded && node.Children != null) {
            foreach (var child in node.Children) {
                totalBranchHeight += PopulateNodeYCacheRecursive(child, cache, ref currentY, currentPath);
            }
        }
        return totalBranchHeight;
    }

    internal static bool TryToggleNodeExpansion(SchemaNode node, float contentMouseY, float mouseX, float treeLeftX, int currentDepth, ref float currentY) {
        const float nodeHeight = 22f;
        const float rowHeight = nodeHeight + 4f;

        if (contentMouseY >= currentY && contentMouseY <= currentY + nodeHeight) {
            const float indentSpacing = 15f;
            float glyphHitLeft = treeLeftX + 6f + (currentDepth * indentSpacing);
            float glyphHitRight = glyphHitLeft + 20f;

            if (node.Children != null && node.Children.Count > 0 && mouseX >= glyphHitLeft && mouseX <= glyphHitRight) {
                node.IsExpanded = !node.IsExpanded;
                return true;
            }
            return false;
        }

        currentY += rowHeight;
        if (node.IsExpanded && node.Children != null) {
            foreach (var child in node.Children) {
                if (TryToggleNodeExpansion(child, contentMouseY, mouseX, treeLeftX, currentDepth + 1, ref currentY)) {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool FindNodePathAtPosition(SchemaNode node, float mouseY, string parentPath, ref string foundPath) {
        string currentPath = string.IsNullOrEmpty(parentPath) ? node.Name : $"{parentPath}/{node.Name}";
        float halfHeight = (node.LastRenderedHeight > 0 ? node.LastRenderedHeight : 22f) / 2f;

        if (node.IsExpanded && node.Children != null) {
            foreach (var child in node.Children) {
                if (FindNodePathAtPosition(child, mouseY, currentPath, ref foundPath)) return true;
            }
        }

        float tolerance = halfHeight + 2f;
        if (mouseY >= node.LastRenderedY - tolerance && mouseY <= node.LastRenderedY + tolerance) {
            foundPath = currentPath;
            return true;
        }
        return false;
    }

    private SKPoint GetSourceEndpointLocation(ConnectionEndpoint source) {
        if (source == null) return SKPoint.Empty;

        if (source.Type == ConnectionEndpointType.SourceNode) {
            float? workspaceY = SourcePanelControl?.GetNodeWorkspaceY(source.NodePath);
            if (workspaceY.HasValue) {
                return new SKPoint(leftTreeWidth, workspaceY.Value);
            }
            return new SKPoint(leftTreeWidth, 40f);
        }

        if (source.Type == ConnectionEndpointType.Functoid && source.FunctoidInstanceId.HasValue) {
            var instance = ActiveFunctoids.FirstOrDefault(f => f.Id == source.FunctoidInstanceId.Value);
            if (instance != null) {
                float absoluteX = leftTreeWidth + instance.X + instance.Width;
                float absoluteY = instance.Y + (instance.Height / 2f);
                return new SKPoint(absoluteX, absoluteY);
            }
        }

        return SKPoint.Empty;
    }

    private SKPoint GetTargetEndpointLocation(ConnectionEndpoint target) {
        if (target == null) return SKPoint.Empty;

        if (target.Type == ConnectionEndpointType.DestinationNode) {
            float? workspaceY = DestinationPanelControl?.GetNodeWorkspaceY(target.NodePath);
            if (workspaceY.HasValue) {
                float absoluteX = Width - rightTreeWidth;
                return new SKPoint(absoluteX, workspaceY.Value);
            }
            return SKPoint.Empty;
        }

        if (target.Type == ConnectionEndpointType.Functoid && target.FunctoidInstanceId.HasValue) {
            var instance = ActiveFunctoids.FirstOrDefault(f => f.Id == target.FunctoidInstanceId.Value);
            if (instance != null) {
                float absoluteX = leftTreeWidth + instance.X;
                int availableSlots = GetFunctoidInputCount(instance);
                int safeInputIndex = Math.Clamp(target.InputIndex, 0, Math.Max(0, availableSlots - 1));
                float absoluteY = GetFunctoidInputSlotY(instance, safeInputIndex);
                return new SKPoint(absoluteX, absoluteY);
            }
        }
        return SKPoint.Empty;
    }

    private static string ExtractMethodNameFromTemplate(string? template, string functoidName) {
        string? extracted = FunctoidInstance.ExtractScriptMethodName(template);
        if (!string.IsNullOrWhiteSpace(extracted)) {
            return extracted;
        }
        string cleanName = functoidName?.Replace(" ", "") ?? string.Empty;
        return string.IsNullOrWhiteSpace(cleanName) ? "Functoid" : cleanName;
    }

    public MappingProjectState BuildProjectState() {
        return new MappingProjectState {
            SourceSchemaPath = MainForm.SourcePath,
            DestinationSchemaPath = MainForm.DestinationPath,
            XsltPath = MainForm.XsltPath,
            ActiveFunctoids = this.ActiveFunctoids.ToList(),
            Connections = this.Connections.ToList(),
            PdfMarkedRegions = this.SourcePanelControl?.MarkedRegions.ToList() ?? new(),
            DestinationConstants = this.DestinationPanelControl?.GetAllConstants() ?? new(),
            LeftTreeWidth = this.leftTreeWidth,
            RightTreeWidth = this.rightTreeWidth,
            PaletteLeft = this.paletteBounds.Left,
            PaletteTop = this.paletteBounds.Top,
            IsPaletteExpanded = this.isPaletteExpanded,
            PdfPageIndex = this.SourcePanelControl?.PdfPageIndex ?? 0,
            PdfZoom = this.SourcePanelControl?.PdfZoom ?? 1.0f,
            PdfPanX = this.SourcePanelControl?.PdfPanX ?? 0f,
            PdfPanY = this.SourcePanelControl?.PdfPanY ?? 0f,
            ShowOutputChecked = this.showOutputChecked,
            SourceScrollY = this.SourcePanelControl?.VirtualScrollY ?? 0f,
            DestinationScrollY = this.DestinationPanelControl?.VirtualScrollY ?? 0f
        };
    }

    public void SaveWorkspaceToFile(string filePath) {
        SaveProjectState(BuildProjectState(), filePath);
    }

    public void SaveProjectState(MappingProjectState state, string filePath) {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir)) {
            Directory.CreateDirectory(dir);
        }

        var serializer = new XmlSerializer(typeof(MappingProjectState));
        using var writer = new StreamWriter(filePath);
        serializer.Serialize(writer, state);
        MainForm.LogSink?.Invoke($"Saved workspace file: {filePath}", "INFO", nameof(SaveProjectState));
    }

    public bool LoadWorkspaceFromFile(string filePath) {
        return LoadWorkspaceFromFile(filePath, out _);
    }

    public bool LoadWorkspaceFromFile(string filePath, out MappingProjectState? loadedState) {
        loadedState = null;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return false;
        string xmlContent = File.ReadAllText(filePath);
        MainForm.LogSink?.Invoke($"Loaded workspace file: {filePath}", "INFO", nameof(LoadWorkspaceFromFile));
        return LoadConfiguration(xmlContent, out loadedState);
    }

    public bool LoadConfiguration(string xmlContent) {
        return LoadConfiguration(xmlContent, out _);
    }

    public bool LoadConfiguration(string xmlContent, out MappingProjectState? loadedState) {
        loadedState = null;
        using var waitCursor = new WaitCursorScope();
        try {
            using var reader = new StringReader(xmlContent);
            using var xmlReader = XmlReader.Create(reader, new XmlReaderSettings { IgnoreWhitespace = false });
            var serializer = new XmlSerializer(typeof(MappingProjectState));
            if (serializer.Deserialize(xmlReader) is MappingProjectState state) {
                loadedState = state;
                if (state.LeftTreeWidth >= 150f) {
                    leftTreeWidth = state.LeftTreeWidth;
                }
                if (state.RightTreeWidth >= 150f) {
                    rightTreeWidth = state.RightTreeWidth;
                }
                if (state.PaletteLeft >= 0f && state.PaletteTop >= 0f) {
                    float pw = paletteBounds.Width;
                    float ph = paletteBounds.Height;
                    paletteBounds = new SKRect(state.PaletteLeft, state.PaletteTop, state.PaletteLeft + pw, state.PaletteTop + ph);
                }
                isPaletteExpanded = state.IsPaletteExpanded;
                showOutputChecked = state.ShowOutputChecked;
                PerformLayout();
                SyncPaletteOverlayBounds();

                if (!string.IsNullOrWhiteSpace(state.SourceSchemaPath) && File.Exists(state.SourceSchemaPath)) {
                    if (state.SourceSchemaPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) {
                        SourcePanelControl.LoadSourceDocumentSchema(state.SourceSchemaPath);
                    } else {
                        MainForm.SourcePath = state.SourceSchemaPath;
                        SourcePanelControl.SourcePath = state.SourceSchemaPath;
                        SourcePanelControl.SourceRoot = MainForm.LoadSchemaFromFile(state.SourceSchemaPath);
                    }
                }

                if (!string.IsNullOrWhiteSpace(state.XsltPath)) {
                    MainForm.XsltPath = state.XsltPath;
                }

                if (!string.IsNullOrWhiteSpace(state.DestinationSchemaPath) && File.Exists(state.DestinationSchemaPath)) {
                    MainForm.DestinationPath = state.DestinationSchemaPath;
                    DestinationPanelControl.DestinationPath = state.DestinationSchemaPath;
                    DestinationRoot = MainForm.LoadSchemaFromFile(state.DestinationSchemaPath);
                }

                DestinationPanelControl?.SetConstants(state.DestinationConstants);

                ActiveFunctoids.Clear();
                if (state.ActiveFunctoids != null) {
                    foreach (var f in state.ActiveFunctoids) {
                        if (f.Definition != null) {
                            var liveDef = AvailableFunctoids.FirstOrDefault(d => d.Id == f.Definition.Id);
                            if (liveDef != null) {
                                bool wasCustomized = f.IsScriptCustomized;
                                f.Definition = liveDef.Clone();
                                if (!wasCustomized && !string.IsNullOrWhiteSpace(liveDef.ScriptTemplate)) {
                                    f.CustomScriptBody = liveDef.ScriptTemplate.Trim();
                                }
                            }
                        }

                        string? scriptMethod = FunctoidInstance.ExtractScriptMethodName(f.CustomScriptBody ?? f.Definition?.ScriptTemplate);
                        if (!string.IsNullOrWhiteSpace(scriptMethod)) {
                            f.CustomMethodName = scriptMethod;
                        }
                        if (f.Definition != null && !string.IsNullOrWhiteSpace(f.CustomScriptBody)) {
                            var constraints = FunctoidAnalyzer.AnalyzeTemplate(f.CustomScriptBody);
                            f.Definition.InputParametersCount = constraints.InitialSlots;
                            f.Definition.IsVariable = constraints.IsVariable;
                        }
                        ActiveFunctoids.Add(f);
                    }
                }

                if (state.PdfMarkedRegions != null && state.PdfMarkedRegions.Count > 0) {
                    SourcePanelControl.SetMarkedRegions(state.PdfMarkedRegions);
                }

                if (!string.IsNullOrWhiteSpace(state.SourceSchemaPath) &&
                    state.SourceSchemaPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) {
                    SourcePanelControl.RestorePdfViewState(state.PdfPageIndex, state.PdfZoom, state.PdfPanX, state.PdfPanY);
                }

                if (SourcePanelControl != null) {
                    SourcePanelControl.VirtualScrollY = state.SourceScrollY;
                }
                if (DestinationPanelControl != null) {
                    DestinationPanelControl.VirtualScrollY = state.DestinationScrollY;
                }

                Connections.Clear();
                if (state.Connections != null) {
                    foreach (var c in state.Connections) {
                        Connections.Add(c);
                    }
                }

                DestinationPanelControl?.SetConstants(state.DestinationConstants);

                SyncConnectedSourcePaths();
                isCanvasDirty = false;
                Invalidate();
                return true;
            }
        } catch (Exception ex) {
            ErrorHelper.HandleException(ex, "Failed to load mapping project");
        }
        return false;
    }

    private void RehydrateFromXslt(string xsltPath) {
        using var waitCursor = new WaitCursorScope();
        try {
            if (string.IsNullOrWhiteSpace(xsltPath) || !File.Exists(xsltPath)) return;

            MainForm.XsltPath = xsltPath;
            string content = File.ReadAllText(xsltPath);
            MainForm.LogSink?.Invoke($"Loaded XSLT project: {xsltPath}", "INFO", nameof(RehydrateFromXslt));

            var regexOptions = System.Text.RegularExpressions.RegexOptions.IgnoreCase;
            var timeout = TimeSpan.FromSeconds(1);

            var sourceMatch = System.Text.RegularExpressions.Regex.Match(
                content, @"<!--\s*SourcePath:\s*(.*?)\s*-->", regexOptions, timeout);
            if (sourceMatch.Success) {
                string srcPath = sourceMatch.Groups[1].Value.Trim();
                if (File.Exists(srcPath)) {
                    if (srcPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) {
                        SourcePanelControl.LoadSourceDocumentSchema(srcPath);
                    } else {
                        MainForm.SourcePath = srcPath;
                        SourcePanelControl.SourcePath = srcPath;
                        SourcePanelControl.SourceRoot = MainForm.LoadSchemaFromFile(srcPath);
                    }
                }
            }

            var destMatch = System.Text.RegularExpressions.Regex.Match(
                content, @"<!--\s*DestinationPath:\s*(.*?)\s*-->", regexOptions, timeout);
            if (destMatch.Success) {
                string destPath = destMatch.Groups[1].Value.Trim();
                if (File.Exists(destPath)) {
                    MainForm.DestinationPath = destPath;
                    DestinationPanelControl.DestinationPath = destPath;
                    DestinationRoot = MainForm.LoadSchemaFromFile(destPath);
                }
            }

            this.Invalidate();
        } catch (Exception ex) {
            ErrorHelper.HandleException(ex, "Failed to rehydrate from XSLT");
        }
    }
    #region Script Modification & Connection Pruning Helpers

    /// <summary>
    /// Called when a functoid's C# script block is edited inside EditorDialog.
    /// Triggers Roslyn re-analysis of parameter ports and updates custom method name tracking.
    /// </summary>
    public void OnFunctoidScriptModified(FunctoidInstance instance) {
        if (instance == null) return;

        string? updatedCode = instance.CustomScriptBody;
        int parsedSlotsCount = 0;

        if (!string.IsNullOrWhiteSpace(updatedCode)) {
            var constraints = FunctoidAnalyzer.AnalyzeTemplate(updatedCode);
            parsedSlotsCount = constraints.InitialSlots;

            if (instance.Definition != null) {
                instance.Definition.InputParametersCount = parsedSlotsCount;
                instance.Definition.IsVariable = constraints.IsVariable;
            }

            string? oldMethodName = instance.CustomMethodName;
            string extractedName = ExtractMethodNameFromTemplate(updatedCode, instance.Definition?.Name ?? "Functoid");
            if (!string.IsNullOrWhiteSpace(extractedName)) {
                instance.CustomMethodName = extractedName;
                if (!string.Equals(oldMethodName, extractedName, StringComparison.Ordinal)) {
                    instance.CustomDisplayName = null;
                }
            }
        }

        PruneOrphanedConnections(instance);
        Invalidate();
    }

    /// <summary>
    /// Removes wire connections targeting input ports that exceed the updated port count limit.
    /// </summary>
    public void PruneOrphanedConnections(FunctoidInstance instance) {
        if (instance == null || instance.Definition == null) return;

        int newMaxSlots = instance.Definition.InputParametersCount;

        if (Connections != null) {
            var obsoleteConnections = Connections.Where(c =>
                c.Target != null &&
                c.Target.Type == ConnectionEndpointType.Functoid &&
                c.Target.FunctoidInstanceId == instance.Id &&
                c.Target.InputIndex >= newMaxSlots
            ).ToList();

            foreach (var connection in obsoleteConnections) {
                Connections.Remove(connection);
            }
        }
    }

    #endregion

    private sealed class PaletteOverlayControl : SKControl {
        private readonly SkiaMapperControl _owner;

        public PaletteOverlayControl(SkiaMapperControl owner) {
            _owner = owner;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Selectable, false);
        }

        protected override void OnPaintSurface(SKPaintSurfaceEventArgs e) {
            base.OnPaintSurface(e);
            var canvas = e.Surface.Canvas;
            var bounds = _owner.paletteBounds;
            canvas.Clear(SKColors.Transparent);
            canvas.Save();
            canvas.Translate(-bounds.Left, -bounds.Top);
            _owner.RenderFunctoidToolPalette(canvas);
            canvas.Restore();
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            var parentArgs = new MouseEventArgs(e.Button, e.Clicks, e.X + Left, e.Y + Top, e.Delta);
            _owner.ProcessLeftClickToolPalette(parentArgs);

            if (_owner.isDraggingPalette || _owner.isDraggingToolboxScrollbar || _owner.draggingPaletteFunctoid != null) {
                Capture = false;
                _owner.Capture = true;
            }

            _owner.SyncPaletteOverlayBounds();
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e) {
            base.OnMouseWheel(e);
            var parentArgs = new MouseEventArgs(e.Button, e.Clicks, e.X + Left, e.Y + Top, e.Delta);
            _owner.OnMouseWheel(parentArgs);
            Invalidate();
        }
    }
}
