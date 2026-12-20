using PdfiumViewer;
using SkiaMapper.Adapters;
using SkiaMapper.Forms;
using SkiaMapper.Models;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SkiaMapper.Controls {
    public class SourceSchemaControl : SKControl {
        #region Events & Callbacks
        public event EventHandler<string>? SourcePathChanged;
        public event EventHandler? SourceSchemaReloaded;

        // Event raised when the user starts dragging a connection wire from a source tree node or PDF marked region
        public event EventHandler<(string NodePath, SKPoint ScreenPoint)>? NodeDragStarted;

        public event EventHandler<PdfMarkedRegion>? MarkedRegionAdded;
        public event EventHandler<PdfMarkedRegion>? MarkedRegionRemoved;
        public event EventHandler? MarkedRegionsChanged;
        #endregion

        #region Fields & Properties
        private SchemaNode? _sourceRoot;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public SchemaNode? SourceRoot {
            get => _sourceRoot;
            set {
                //_sourceRoot = value;
                _sourceNodeYCache.Clear();
                Invalidate();
            }
        }

        private string _sourcePath = string.Empty;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string SourcePath {
            get => _sourcePath;
            set {
                _sourcePath = value;
                Invalidate();
            }
        }

        private float sourceVirtualScrollY = 0f;
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public float VirtualScrollY {
            get => sourceVirtualScrollY;
            set {
                sourceVirtualScrollY = Math.Min(0f, value);
                Invalidate();
            }
        }
        private float maxSourceContentHeight = 0f;
        private bool isDraggingSourceScrollbar = false;
        private float scrollbarDragStartY = 0f;
        private float scrollbarDragStartScrollY = 0f;

        // PDFium Preview & Marked Region State
        private SKImage? _pdfPreviewImage;
        private SizeF _pdfPagePoints;
        private int _pdfPreviewPageIndex = 0;
        private int _pdfPageCount = 0;
        private const float PdfPreviewPaneHeight = 230f;
        private const float PdfFooterHeight = 28f;
        private float _pdfZoom = 1.0f;
        private const float PdfMinZoom = 1.0f;
        private const float PdfMaxZoom = 4.0f;
        private const float PdfZoomStep = 0.25f;
        private float _pdfPanX = 0f;
        private float _pdfPanY = 0f;
        private bool _isPanningPdf = false;
        private Point _pdfPanStartMouse;
        private float _pdfPanStartX;
        private float _pdfPanStartY;
        private SKRect _pdfRenderedPageRect;
        private SKRect _pdfPrevPageRect;
        private SKRect _pdfNextPageRect;
        private SKRect _pdfZoomOutRect;
        private SKRect _pdfZoomResetRect;
        private SKRect _pdfZoomInRect;

        private readonly List<PdfMarkedRegion> _markedRegions = new();
        public IReadOnlyList<PdfMarkedRegion> MarkedRegions => _markedRegions;

        public int PdfPageIndex => _pdfPreviewPageIndex;
        public float PdfZoom => _pdfZoom;
        public float PdfPanX => _pdfPanX;
        public float PdfPanY => _pdfPanY;

        private readonly HashSet<string> _connectedNodePaths = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _wireHighlightedNodePaths = new(StringComparer.OrdinalIgnoreCase);
        private string? _draggingNodePath;
        private Guid? _selectedRegionId;
        private Guid? _contextRegionId;
        private Guid? _drawingParentRegionId;
        private bool _isDrawingRegion = false;
        private SKPoint _regionDrawStart;
        private SKPoint _regionDrawCurrent;
        private ContextMenuStrip? _regionContextMenu;
        private ToolStripMenuItem? _promoteToTableItem;

        private bool IsPdfSourceFile =>
            !string.IsNullOrWhiteSpace(_sourcePath) &&
            _sourcePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(_sourcePath);

        private bool IsPdfOnlyMode =>
            IsPdfSourceFile &&
            _sourceRoot == null &&
            _pdfPreviewImage != null;

        private bool HasActivePdfPreview =>
            IsPdfSourceFile &&
            _sourceRoot != null &&
            _pdfPreviewImage != null;

        // Caching rendered node vertical coordinates
        private readonly Dictionary<string, float> _sourceNodeYCache = [];

        // Plugin architecture registry fields
        private readonly PdfDocumentSourceAdapter _pdfAdapter = new();
        private readonly List<ISourceDocumentPlugin> _plugins;
        private ISourceDocumentPlugin? _activePlugin;

        // Hit-test rectangles
        private SKRect sourceFileEllipsisRect;
        private SKRect sourceFileViewRect;
        private SKRect sourceFileEditRect;
        private SKRect sourceFindRect;
        private SKRect sourceHelpRect;
        private SKRect sourceCollapseRect;
        private readonly HashSet<string> _searchMatches = new(StringComparer.Ordinal);
        private List<string> _orderedSearchMatches = new();
        private string? _activeSearchMatchPath;
        private int _activeSearchIndex = -1;
        private string _lastSearchQuery = string.Empty;
        private SchemaFindDialog? _findDialog;
        private const float HeaderHeight = 32f;

        // Fonts & Paints
        private readonly SKFont _headerButtonFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 12f);
        private readonly SKFont _headerTitleFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 11f);
        private readonly SKFont _regionLabelFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Bold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 10.5f);
        private readonly SKFont _footerFont = new(SKTypeface.FromFamilyName("Segoe UI", SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright), 10.5f);
        private SKTypeface? iconTypeface;
        #endregion

        public SourceSchemaControl() {
            _plugins = new List<ISourceDocumentPlugin> {
                new XmlSourcePlugin(),
                _pdfAdapter
            };

            this.DoubleBuffered = true;
            this.Dock = DockStyle.Fill;
            this.SetStyle(ControlStyles.Selectable, true);

            this.MouseWheel += SourceSchemaControl_MouseWheel;
            InitializeRegionContextMenu();

            // Load icon typeface if available
            try {
                var assembly = System.Reflection.Assembly.GetExecutingAssembly();
                string resourceName = "SkiaMapper.MaterialIcons-Regular.ttf";
                using var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream != null) {
                    iconTypeface = SKTypeface.FromStream(stream);
                }
            } catch {
                // Fallback if font resource is missing
            }
        }

        private void InitializeRegionContextMenu() {
            _regionContextMenu = new ContextMenuStrip();

            var renameItem = new ToolStripMenuItem("Rename Input Field...");
            renameItem.Click += (s, e) => RenameContextRegion();
            _regionContextMenu.Items.Add(renameItem);

            var toggleLoopItem = new ToolStripMenuItem("Toggle Repeating Loop (Iterations)");
            toggleLoopItem.Click += (s, e) => ToggleContextRegionLoop();
            _regionContextMenu.Items.Add(toggleLoopItem);

            _promoteToTableItem = new ToolStripMenuItem("Promote to Table");
            _promoteToTableItem.Click += (s, e) => PromoteContextRegionToTable();
            _regionContextMenu.Items.Add(_promoteToTableItem);

            _regionContextMenu.Opening += (s, e) => {
                var region = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId);
                if (_promoteToTableItem != null) {
                    _promoteToTableItem.Enabled = region != null && !region.IsTable && !region.ParentRegionId.HasValue;
                }
            };

            var addChildItem = new ToolStripMenuItem("Add Child Field Inside");
            addChildItem.Click += (s, e) => {
                if (!_contextRegionId.HasValue) return;
                var parent = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId.Value);
                if (parent == null) return;
                parent.IsLoop = true;
                _drawingParentRegionId = parent.Id;
                MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
            };
            _regionContextMenu.Items.Add(addChildItem);

            var copyTextItem = new ToolStripMenuItem("Copy Extracted Text");
            copyTextItem.Click += (s, e) => {
                var region = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId);
                if (region != null && !string.IsNullOrEmpty(region.ExtractedText)) {
                    try {
                        Clipboard.SetText(region.ExtractedText);
                    } catch { }
                }
            };
            _regionContextMenu.Items.Add(copyTextItem);

            _regionContextMenu.Items.Add(new ToolStripSeparator());

            var deleteItem = new ToolStripMenuItem("Delete Marked Area");
            deleteItem.Click += (s, e) => {
                if (_contextRegionId.HasValue) {
                    RemoveMarkedRegion(_contextRegionId.Value);
                }
            };
            _regionContextMenu.Items.Add(deleteItem);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                _pdfPreviewImage?.Dispose();
                _pdfPreviewImage = null;
                _regionContextMenu?.Dispose();
                _regionContextMenu = null;
                _findDialog?.Dispose();
                _findDialog = null;
            }
            base.Dispose(disposing);
        }

        public void DisplayPdfPreview(string filePath, int pageIndex = 0) {
            _pdfPreviewImage?.Dispose();
            _pdfPreviewImage = null;
            _pdfPagePoints = SizeF.Empty;
            _pdfRenderedPageRect = SKRect.Empty;
            _pdfPageCount = 0;
            _pdfZoom = 1.0f;
            _pdfPanX = 0f;
            _pdfPanY = 0f;

            if (!string.IsNullOrWhiteSpace(filePath) &&
                filePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(filePath)) {
                using var waitCursor = new WaitCursorScope();
                try {
                    using var pdfiumDoc = PdfiumViewer.PdfDocument.Load(filePath);
                    _pdfPageCount = pdfiumDoc.PageCount;
                    if (_pdfPageCount > 0) {
                        _pdfPreviewPageIndex = Math.Clamp(pageIndex, 0, _pdfPageCount - 1);
                        var pageSize = pdfiumDoc.PageSizes[_pdfPreviewPageIndex];
                        _pdfPagePoints = pageSize;
                        const float dpi = 300f;
                        float scale = dpi / 72f;
                        int width = Math.Max(1, (int)(pageSize.Width * scale));
                        int height = Math.Max(1, (int)(pageSize.Height * scale));

                        using var renderedImage = pdfiumDoc.Render(
                            _pdfPreviewPageIndex,
                            width,
                            height,
                            dpi,
                            dpi,
                            PdfRenderFlags.LcdText | PdfRenderFlags.Annotations | PdfRenderFlags.CorrectFromDpi);
                        using var ms = new MemoryStream();
                        renderedImage.Save(ms, ImageFormat.Png);
                        ms.Position = 0;
                        using var decodedBitmap = SKBitmap.Decode(ms);
                        if (decodedBitmap != null) {
                            _pdfPreviewImage = SKImage.FromBitmap(decodedBitmap);
                            MainForm.LogSink?.Invoke($"Loaded PDF page {_pdfPreviewPageIndex + 1}/{_pdfPageCount}: {filePath}", "INFO", nameof(DisplayPdfPreview));
                        }
                    } else {
                        _pdfPreviewPageIndex = 0;
                    }
                } catch (Exception ex) {
                    ErrorHelper.HandleException(ex, "Failed to render PDF preview");
                }
            } else {
                _pdfPreviewPageIndex = 0;
            }

            Invalidate();
            this.Parent?.Invalidate();
        }

        public void SetMarkedRegions(IEnumerable<PdfMarkedRegion>? regions) {
            _markedRegions.Clear();
            _selectedRegionId = null;

            if (regions != null) {
                using var waitCursor = new WaitCursorScope();
                foreach (var r in regions) {
                    if (r == null) continue;
                    if (string.IsNullOrWhiteSpace(r.ExtractedText) && IsPdfSourceFile) {
                        r.ExtractedText = _pdfAdapter.ExtractTextFromRegion(_sourcePath, r);
                    }
                    _markedRegions.Add(r);
                }
            }

            Invalidate();
            this.Parent?.Invalidate();
        }

        public void ClearMarkedRegions() {
            if (_markedRegions.Count == 0) return;
            var removed = _markedRegions.ToList();
            _markedRegions.Clear();
            _selectedRegionId = null;
            foreach (var region in removed) {
                MarkedRegionRemoved?.Invoke(this, region);
            }
            MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            this.Parent?.Invalidate();
        }

        public void SetConnectedNodePaths(IEnumerable<string>? connectedPaths) {
            _connectedNodePaths.Clear();
            if (connectedPaths != null) {
                foreach (string path in connectedPaths) {
                    if (!string.IsNullOrWhiteSpace(path)) {
                        _connectedNodePaths.Add(path);
                    }
                }
            }
            Invalidate();
        }

        public void SetDraggingNodePath(string? nodePath) {
            if (!string.Equals(_draggingNodePath, nodePath, StringComparison.Ordinal)) {
                _draggingNodePath = nodePath;
                Invalidate();
            }
        }

        public void SetHighlightedWireSourcePaths(IEnumerable<string>? nodePaths) {
            _wireHighlightedNodePaths.Clear();
            if (nodePaths != null) {
                foreach (string path in nodePaths) {
                    if (!string.IsNullOrWhiteSpace(path)) {
                        _wireHighlightedNodePaths.Add(path);
                    }
                }
            }

            if (_wireHighlightedNodePaths.Count > 0 && (IsPdfOnlyMode || HasActivePdfPreview)) {
                var matchedRegion = _markedRegions.FirstOrDefault(r => _wireHighlightedNodePaths.Contains(r.ToNodePath()));
                if (matchedRegion != null && matchedRegion.PageNumber >= 1 && matchedRegion.PageNumber - 1 != _pdfPreviewPageIndex) {
                    DisplayPdfPreview(_sourcePath, matchedRegion.PageNumber - 1);
                    return;
                }
            }

            Invalidate();
        }

        public string BuildPdfSourceXml() {
            return _pdfAdapter.BuildMarkedFieldsXml(_sourcePath, _markedRegions);
        }

        private float GetTreeViewableHeight(float totalHeight) {
            if (IsPdfOnlyMode) return 0f;
            float reservedPreviewHeight = HasActivePdfPreview ? PdfPreviewPaneHeight : 0f;
            return Math.Max(0f, totalHeight - HeaderHeight - reservedPreviewHeight);
        }

        public float? GetNodeVisualY(string nodePath) {
            if (string.IsNullOrEmpty(nodePath)) return null;

            if (PdfMarkedRegion.TryParseRegionId(nodePath, out Guid regionId)) {
                return GetRegionWorkspaceY(regionId);
            }

            if (IsPdfOnlyMode) return null;
            if (_sourceNodeYCache.TryGetValue(nodePath, out float contentY)) {
                return HeaderHeight + 8f + sourceVirtualScrollY + contentY;
            }
            return null;
        }

        public float? GetNodeWorkspaceY(string nodePath) {
            if (string.IsNullOrEmpty(nodePath)) return null;

            if (PdfMarkedRegion.TryParseRegionId(nodePath, out Guid regionId)) {
                return GetRegionWorkspaceY(regionId);
            }

            if (IsPdfOnlyMode) return null;

            if (_sourceNodeYCache.TryGetValue(nodePath, out float contentY)) {
                return HeaderHeight + 8f + sourceVirtualScrollY + contentY;
            }
            return null;
        }

        private SKRect ComputePdfRenderedPageRect(int width, int height) {
            if (_pdfPreviewImage == null) return SKRect.Empty;

            float paneTop = IsPdfOnlyMode
                ? HeaderHeight
                : Math.Max(HeaderHeight, height - PdfPreviewPaneHeight);
            float footerHeight = IsPdfOnlyMode ? PdfFooterHeight : 0f;
            float paneBottom = Math.Max(paneTop, height - footerHeight);
            float paneHeight = Math.Max(0f, paneBottom - paneTop);
            if (paneHeight <= 0f) return SKRect.Empty;

            float pad = 8f;
            float availW = Math.Max(1f, width - (pad * 2f));
            float availH = Math.Max(1f, paneHeight - (pad * 2f));
            float baseRatio = Math.Min(availW / _pdfPreviewImage.Width, availH / _pdfPreviewImage.Height);
            float zoom = IsPdfOnlyMode ? _pdfZoom : 1.0f;
            float ratio = baseRatio * zoom;

            float drawW = _pdfPreviewImage.Width * ratio;
            float drawH = _pdfPreviewImage.Height * ratio;

            if (IsPdfOnlyMode) {
                float maxPanX = Math.Max(0f, (drawW - availW) * 0.5f);
                float maxPanY = Math.Max(0f, (drawH - availH) * 0.5f);
                _pdfPanX = Math.Clamp(_pdfPanX, -maxPanX, maxPanX);
                _pdfPanY = Math.Clamp(_pdfPanY, -maxPanY, maxPanY);
            }

            float drawX = ((width - drawW) / 2f) + (IsPdfOnlyMode ? _pdfPanX : 0f);
            float drawY = paneTop + ((paneHeight - drawH) / 2f) + (IsPdfOnlyMode ? _pdfPanY : 0f);

            return new SKRect(drawX, drawY, drawX + drawW, drawY + drawH);
        }

        private void SetPdfZoom(float newZoom, SKPoint? anchorPoint = null) {
            if (_pdfPreviewImage == null || !IsPdfOnlyMode) return;

            float clampedZoom = Math.Clamp(newZoom, PdfMinZoom, PdfMaxZoom);
            if (Math.Abs(clampedZoom - _pdfZoom) < 0.001f) return;

            SKRect oldRect = ComputePdfRenderedPageRect(Width, Height);
            float oldZoom = _pdfZoom;
            _pdfZoom = clampedZoom;

            if (_pdfZoom <= PdfMinZoom + 0.001f) {
                _pdfZoom = 1.0f;
                _pdfPanX = 0f;
                _pdfPanY = 0f;
            } else if (anchorPoint.HasValue && !oldRect.IsEmpty && oldZoom > 0f) {
                float scaleFactor = _pdfZoom / oldZoom;
                float centerX = Width * 0.5f;
                float paneTop = HeaderHeight;
                float paneHeight = Math.Max(1f, Height - PdfFooterHeight - paneTop);
                float centerY = paneTop + (paneHeight * 0.5f);

                float relX = anchorPoint.Value.X - (centerX + _pdfPanX);
                float relY = anchorPoint.Value.Y - (centerY + _pdfPanY);
                _pdfPanX += relX * (1f - scaleFactor);
                _pdfPanY += relY * (1f - scaleFactor);
            }

            _pdfRenderedPageRect = ComputePdfRenderedPageRect(Width, Height);
            Invalidate();
            this.Parent?.Invalidate();
        }

        public void RestorePdfViewState(int pageIndex, float zoom, float panX, float panY) {
            if (!IsPdfSourceFile) return;

            if (_pdfPageCount > 0) {
                int clampedPage = Math.Clamp(pageIndex, 0, _pdfPageCount - 1);
                if (clampedPage != _pdfPreviewPageIndex) {
                    DisplayPdfPreview(_sourcePath, clampedPage);
                }
            }

            _pdfZoom = Math.Clamp(zoom <= 0f ? 1.0f : zoom, PdfMinZoom, PdfMaxZoom);
            if (_pdfZoom <= PdfMinZoom + 0.001f) {
                _pdfZoom = 1.0f;
                _pdfPanX = 0f;
                _pdfPanY = 0f;
            } else {
                _pdfPanX = panX;
                _pdfPanY = panY;
            }

            _pdfRenderedPageRect = ComputePdfRenderedPageRect(Width, Height);
            Invalidate();
            this.Parent?.Invalidate();
        }

        private float? GetRegionWorkspaceY(Guid regionId) {
            var region = _markedRegions.FirstOrDefault(r => r.Id == regionId);
            if (region == null) return null;

            if (region.PageNumber == _pdfPreviewPageIndex + 1) {
                SKRect pageRect = ComputePdfRenderedPageRect(Width, Height);
                if (!pageRect.IsEmpty) {
                    float rawY = pageRect.Top + ((region.NormalizedY + (region.NormalizedHeight * 0.5f)) * pageRect.Height);
                    float minY = HeaderHeight + 4f;
                    float maxY = Math.Max(minY, Height - PdfFooterHeight - 4f);
                    return Math.Clamp(rawY, minY, maxY);
                }
            }

            // Anchor wires from other pages cleanly near the top-right edge of the PDF pane
            return HeaderHeight + 16f;
        }

        private SKRect GetRegionScreenRect(PdfMarkedRegion region) {
            SKRect pageRect = !_pdfRenderedPageRect.IsEmpty
                ? _pdfRenderedPageRect
                : ComputePdfRenderedPageRect(Width, Height);
            if (pageRect.IsEmpty) return SKRect.Empty;

            float left = pageRect.Left + (region.NormalizedX * pageRect.Width);
            float top = pageRect.Top + (region.NormalizedY * pageRect.Height);
            float right = left + (region.NormalizedWidth * pageRect.Width);
            float bottom = top + (region.NormalizedHeight * pageRect.Height);
            return new SKRect(left, top, right, bottom);
        }

        private string GetRegionDisplayLabel(PdfMarkedRegion region) {
            string baseName = string.IsNullOrWhiteSpace(region.Name) ? "Field" : region.Name;
            bool isLoop = region.IsLoop || _markedRegions.Any(r => r.ParentRegionId == region.Id);
            return isLoop ? $"{baseName} [Loop]" : baseName;
        }

        private SKRect GetRegionLabelPillRect(PdfMarkedRegion region, SKRect rect) {
            string labelText = GetRegionDisplayLabel(region);
            float textWidth = _regionLabelFont.MeasureText(labelText);
            float pillW = textWidth + 10f;
            float pillH = 15f;
            float pillTop = rect.Top - pillH - 1f;
            if (pillTop < HeaderHeight + 2f) {
                pillTop = rect.Top + 1f;
            }
            float pillLeft = region.LabelOnRight ? (rect.Right - pillW) : rect.Left;
            return new SKRect(pillLeft, pillTop, pillLeft + pillW, pillTop + pillH);
        }

        private PdfMarkedRegion? HitTestMarkedRegionLabel(float x, float y) {
            int currentPageNum = _pdfPreviewPageIndex + 1;
            for (int i = _markedRegions.Count - 1; i >= 0; i--) {
                var region = _markedRegions[i];
                if (region.PageNumber != currentPageNum) continue;

                SKRect rect = GetRegionScreenRect(region);
                if (rect.Width <= 0 || rect.Height <= 0) continue;

                SKRect pillRect = GetRegionLabelPillRect(region, rect);
                if (pillRect.Contains(x, y)) {
                    return region;
                }
            }
            return null;
        }

        private bool IsPointOnRegionPort(PdfMarkedRegion region, float x, float y) {
            SKRect rect = GetRegionScreenRect(region);
            if (rect.Width <= 0 || rect.Height <= 0) return false;
            float dx = x - rect.Right;
            float dy = y - rect.MidY;
            return (dx * dx) + (dy * dy) <= 100f; // within 10px of port center
        }

        private PdfMarkedRegion? HitTestMarkedRegion(float x, float y) {
            int currentPageNum = _pdfPreviewPageIndex + 1;

            // Check child regions first so nested fields inside a loop are hit-tested before the parent loop box
            for (int pass = 0; pass < 2; pass++) {
                bool wantChildren = (pass == 0);
                for (int i = _markedRegions.Count - 1; i >= 0; i--) {
                    var region = _markedRegions[i];
                    if (region.PageNumber != currentPageNum) continue;
                    if (region.ParentRegionId.HasValue != wantChildren) continue;

                    SKRect rect = GetRegionScreenRect(region);
                    // Allow clicking anywhere inside the box or its protruding right-edge port circle
                    SKRect expandedHit = new SKRect(rect.Left - 2f, rect.Top - 2f, rect.Right + 10f, rect.Bottom + 2f);
                    if (expandedHit.Contains(x, y)) {
                        return region;
                    }
                }
            }
            return null;
        }

        private SKPoint ClampToPdfPage(SKPoint pt) {
            SKRect bounds = _pdfRenderedPageRect;
            if (_drawingParentRegionId.HasValue) {
                var parent = _markedRegions.FirstOrDefault(r => r.Id == _drawingParentRegionId.Value);
                if (parent != null) {
                    SKRect parentRect = GetRegionScreenRect(parent);
                    if (!parentRect.IsEmpty) {
                        bounds = parentRect;
                    }
                }
            }
            if (bounds.IsEmpty) return pt;
            float cx = Math.Clamp(pt.X, bounds.Left, bounds.Right);
            float cy = Math.Clamp(pt.Y, bounds.Top, bounds.Bottom);
            return new SKPoint(cx, cy);
        }

        private void SourceSchemaControl_MouseWheel(object? sender, MouseEventArgs e) {
            if (IsPdfOnlyMode) {
                if ((ModifierKeys & Keys.Control) == Keys.Control) {
                    float deltaZoom = e.Delta > 0 ? PdfZoomStep : -PdfZoomStep;
                    SetPdfZoom(_pdfZoom + deltaZoom, new SKPoint(e.X, e.Y));
                } else if (_pdfZoom > 1.01f) {
                    _pdfPanY += e.Delta > 0 ? 36f : -36f;
                    _pdfRenderedPageRect = ComputePdfRenderedPageRect(Width, Height);
                    Invalidate();
                    this.Parent?.Invalidate();
                } else {
                    float deltaZoom = e.Delta > 0 ? PdfZoomStep : -PdfZoomStep;
                    SetPdfZoom(_pdfZoom + deltaZoom, new SKPoint(e.X, e.Y));
                }
                return;
            }

            float viewableHeight = GetTreeViewableHeight(Height);
            if (maxSourceContentHeight <= viewableHeight) {
                sourceVirtualScrollY = 0f;
                _drawingParentRegionId = null;
                Invalidate();
                return;
            }

            int scrollDelta = e.Delta > 0 ? 30 : -30;
            sourceVirtualScrollY += scrollDelta;
            float minScrollY = -(maxSourceContentHeight - viewableHeight);
            sourceVirtualScrollY = Math.Clamp(sourceVirtualScrollY, minScrollY, 0f);
            Invalidate();
            this.Parent?.Invalidate();
        }

        protected override void OnPaintSurface(SKPaintSurfaceEventArgs e) {
            base.OnPaintSurface(e);
            _sourceNodeYCache.Clear();

            var canvas = e.Surface.Canvas;
            int w = e.Info.Width;
            int h = e.Info.Height;
            canvas.Clear(SKColors.GhostWhite);

            // 1. Draw Header Background & Border
            SKRect leftHeaderRect = new SKRect(0, 0, w, HeaderHeight);
            using (var headerBg = new SKPaint { Color = new SKColor(230, 235, 242), Style = SKPaintStyle.Fill, IsAntialias = true }) {
                canvas.DrawRect(leftHeaderRect, headerBg);
            }
            using (var headerBorder = new SKPaint { Color = new SKColor(180, 190, 205), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true }) {
                canvas.DrawLine(0, HeaderHeight, w, HeaderHeight, headerBorder);
            }

            // 2. Setup Header Action Buttons (Ellipsis, View, Edit)
            float btnWidth = 24f;
            float btnHeight = 20f;
            sourceFileEllipsisRect = new SKRect(w - btnWidth - 6f, (HeaderHeight - btnHeight) / 2f, w - 6f, (HeaderHeight + btnHeight) / 2f);
            sourceFileViewRect = new SKRect(sourceFileEllipsisRect.Left - btnWidth - 4f, sourceFileEllipsisRect.Top, sourceFileEllipsisRect.Left - 4f, sourceFileEllipsisRect.Bottom);
            sourceFileEditRect = new SKRect(sourceFileViewRect.Left - btnWidth - 4f, sourceFileViewRect.Top, sourceFileViewRect.Left - 4f, sourceFileViewRect.Bottom);
            bool showCollapseTree = _sourceRoot != null && !IsPdfOnlyMode;
            sourceFindRect = new SKRect(sourceFileEditRect.Left - btnWidth - 4f, sourceFileEditRect.Top, sourceFileEditRect.Left - 4f, sourceFileEditRect.Bottom);
            sourceHelpRect = new SKRect(sourceFindRect.Left - btnWidth - 4f, sourceFindRect.Top, sourceFindRect.Left - 4f, sourceFindRect.Bottom);
            sourceCollapseRect = showCollapseTree
                ? new SKRect(sourceHelpRect.Left - btnWidth - 4f, sourceHelpRect.Top, sourceHelpRect.Left - 4f, sourceHelpRect.Bottom)
                : SKRect.Empty;

            using (var btnBg = new SKPaint { Color = new SKColor(210, 220, 235), Style = SKPaintStyle.Fill, IsAntialias = true })
            using (var btnBorder = new SKPaint { Color = new SKColor(160, 175, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true })
            using (var btnTextPaint = new SKPaint { Color = new SKColor(40, 50, 70), IsAntialias = true })
            using (var iconStroke = new SKPaint { Color = new SKColor(40, 50, 70), Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f, IsAntialias = true })
            using (var iconFill = new SKPaint { Color = new SKColor(40, 50, 70), Style = SKPaintStyle.Fill, IsAntialias = true }) {

                // Ellipsis button (...)
                canvas.DrawRoundRect(sourceFileEllipsisRect, 3f, 3f, btnBg);
                canvas.DrawRoundRect(sourceFileEllipsisRect, 3f, 3f, btnBorder);
                canvas.DrawText("...", sourceFileEllipsisRect.MidX, sourceFileEllipsisRect.MidY + 4f, SKTextAlign.Center, _headerButtonFont, btnTextPaint);

                // View button (Eye icon)
                canvas.DrawRoundRect(sourceFileViewRect, 3f, 3f, btnBg);
                canvas.DrawRoundRect(sourceFileViewRect, 3f, 3f, btnBorder);
                float cx1 = sourceFileViewRect.MidX, cy1 = sourceFileViewRect.MidY;
                using (var eyePath = new SKPath()) {
                    eyePath.MoveTo(cx1 - 7f, cy1);
                    eyePath.QuadTo(cx1, cy1 - 6f, cx1 + 7f, cy1);
                    eyePath.QuadTo(cx1, cy1 + 6f, cx1 - 7f, cy1);
                    canvas.DrawPath(eyePath, iconStroke);
                }
                canvas.DrawCircle(cx1, cy1, 2f, iconFill);

                // Edit button (Pencil icon)
                canvas.DrawRoundRect(sourceFileEditRect, 3f, 3f, btnBg);
                canvas.DrawRoundRect(sourceFileEditRect, 3f, 3f, btnBorder);
                if (iconTypeface != null) {
                    using var iconFont = new SKFont(iconTypeface, 12f);
                    canvas.DrawText("\uE3C9", sourceFileEditRect.MidX, sourceFileEditRect.MidY + 4f, SKTextAlign.Center, iconFont, btnTextPaint);
                }

                // Find button (Magnifying glass icon)
                if (_searchMatches.Count > 0) {
                    using var activeFindBg = new SKPaint { Color = new SKColor(254, 243, 199), Style = SKPaintStyle.Fill, IsAntialias = true };
                    canvas.DrawRoundRect(sourceFindRect, 3f, 3f, activeFindBg);
                } else {
                    canvas.DrawRoundRect(sourceFindRect, 3f, 3f, btnBg);
                }
                canvas.DrawRoundRect(sourceFindRect, 3f, 3f, btnBorder);
                SchemaFindDialog.DrawFindIcon(canvas, sourceFindRect, iconStroke);

                // Help button (?)
                HelpNotePopup.DrawHelpButton(canvas, sourceHelpRect, btnBg, btnBorder, _headerButtonFont, btnTextPaint);

                // Collapse/Expand Tree button (shown when XML/schema tree is loaded)
                if (showCollapseTree) {
                    canvas.DrawRoundRect(sourceCollapseRect, 3f, 3f, btnBg);
                    canvas.DrawRoundRect(sourceCollapseRect, 3f, 3f, btnBorder);
                    SkiaMapperControl.DrawCollapseTreeIcon(canvas, sourceCollapseRect, iconStroke, SkiaMapperControl.IsTreeCollapsed(_sourceRoot));
                }
            }

            // Header Label Text
            float labelRightEdge = showCollapseTree ? sourceCollapseRect.Left - 4f : sourceHelpRect.Left - 4f;
            SKRect labelClipRect = new SKRect(0, 0, labelRightEdge, HeaderHeight);
            string sourceLabelText = !string.IsNullOrWhiteSpace(_sourcePath) ? $"Source: {Path.GetFileName(_sourcePath)}" : "Source Document";

            canvas.Save();
            canvas.ClipRect(labelClipRect);
            using (var headerTextPaint = new SKPaint { Color = new SKColor(50, 65, 85), IsAntialias = true }) {
                canvas.DrawText(sourceLabelText, 12f, 21f, SKTextAlign.Left, _headerTitleFont, headerTextPaint);
            }
            canvas.Restore();

            if (IsPdfOnlyMode) {
                maxSourceContentHeight = 0f;
                DrawPdfPreview(canvas, w, h);
                return;
            }

            float reservedPreviewHeight = HasActivePdfPreview ? PdfPreviewPaneHeight : 0f;
            float treeBottom = h - reservedPreviewHeight;

            // 3. Render Tree Nodes with Clipping & Virtual Scroll
            SKRect sourceClipArea = new SKRect(0, HeaderHeight, w, treeBottom);
            canvas.Save();
            canvas.ClipRect(sourceClipArea);

            float currentY = 0f;
            if (_sourceRoot != null) {
                maxSourceContentHeight = RenderTreeElement(canvas, _sourceRoot, 15f, ref currentY, 0, "");
            } else {
                maxSourceContentHeight = 0f;
            }
            canvas.Restore();

            // 4. Draw Scrollbar if content overflows visible tree area
            float viewableHeight = Math.Max(0f, treeBottom - HeaderHeight);
            if (maxSourceContentHeight > viewableHeight && viewableHeight > 0f) {
                float scrollbarWidth = 5f;
                float trackLeft = w - scrollbarWidth - 4f;
                float trackTop = HeaderHeight + 4f;
                float trackHeight = viewableHeight - 8f;

                float viewRatio = trackHeight / maxSourceContentHeight;
                float thumbHeight = Math.Max(25f, trackHeight * viewRatio);
                float scrollMaxVirtual = maxSourceContentHeight - trackHeight;
                float scrollPercent = scrollMaxVirtual <= 0 ? 0 : (-sourceVirtualScrollY / scrollMaxVirtual);
                float thumbTop = trackTop + ((trackHeight - thumbHeight) * scrollPercent);

                using var trackPaint = new SKPaint { Color = new SKColor(220, 225, 235, 120), Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(trackLeft, trackTop, trackLeft + scrollbarWidth, trackTop + trackHeight), 2.5f, 2.5f, trackPaint);

                using var thumbPaint = new SKPaint { Color = new SKColor(150, 165, 180, 200), Style = SKPaintStyle.Fill, IsAntialias = true };
                canvas.DrawRoundRect(new SKRect(trackLeft, thumbTop, trackLeft + scrollbarWidth, thumbTop + thumbHeight), 2.5f, 2.5f, thumbPaint);
            }

            // 5. Render PDFium Page Preview Pane when _sourceRoot is present alongside a PDF
            if (HasActivePdfPreview) {
                DrawPdfPreview(canvas, w, h);
            }
        }

        private void DrawPdfPreview(SKCanvas canvas, int width, int height) {
            if (_pdfPreviewImage == null) return;

            float paneTop = IsPdfOnlyMode
                ? HeaderHeight
                : Math.Max(HeaderHeight, height - PdfPreviewPaneHeight);
            float footerHeight = IsPdfOnlyMode ? PdfFooterHeight : 0f;
            float paneBottom = Math.Max(paneTop, height - footerHeight);
            float paneHeight = Math.Max(0f, paneBottom - paneTop);
            if (paneHeight <= 0f) return;

            var paneRect = new SKRect(0, paneTop, width, paneBottom);

            using var bgPaint = new SKPaint { Color = new SKColor(236, 240, 246), Style = SKPaintStyle.Fill };
            canvas.DrawRect(paneRect, bgPaint);

            if (!IsPdfOnlyMode) {
                using var borderPaint = new SKPaint { Color = new SKColor(170, 180, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
                canvas.DrawLine(0, paneTop, width, paneTop, borderPaint);
            }

            _pdfRenderedPageRect = ComputePdfRenderedPageRect(width, height);
            if (_pdfRenderedPageRect.IsEmpty) return;

            canvas.Save();
            canvas.ClipRect(paneRect);

            // Page drop shadow + crisp mipmapped rendering + border
            using (var shadowPaint = new SKPaint { Color = new SKColor(0, 0, 0, 28), Style = SKPaintStyle.Fill }) {
                canvas.DrawRect(new SKRect(_pdfRenderedPageRect.Left + 2f, _pdfRenderedPageRect.Top + 2f, _pdfRenderedPageRect.Right + 2f, _pdfRenderedPageRect.Bottom + 2f), shadowPaint);
            }
            using (var pdfPaint = new SKPaint { IsAntialias = true }) {
                canvas.DrawImage(
                    _pdfPreviewImage,
                    _pdfRenderedPageRect,
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear),
                    pdfPaint);
            }
            using (var pageBorderPaint = new SKPaint { Color = new SKColor(180, 190, 205), Style = SKPaintStyle.Stroke, StrokeWidth = 1f }) {
                canvas.DrawRect(_pdfRenderedPageRect, pageBorderPaint);
            }

            if (IsPdfOnlyMode) {
                DrawMarkedRegionsOverlay(canvas, width);
            }

            canvas.Restore();

            if (IsPdfOnlyMode) {
                DrawPdfFooterBar(canvas, width, height);
            }
        }

        private void DrawMarkedRegionsOverlay(SKCanvas canvas, int controlWidth) {
            int currentPageNum = _pdfPreviewPageIndex + 1;

            // Draw top-level / loop regions first, then nested child regions on top
            foreach (var region in _markedRegions.OrderBy(r => r.ParentRegionId.HasValue ? 1 : 0)) {
                if (region.PageNumber != currentPageNum) continue;

                SKRect rect = GetRegionScreenRect(region);
                if (rect.Width <= 0 || rect.Height <= 0) continue;

                string nodePath = region.ToNodePath();
                bool isConnected = _connectedNodePaths.Contains(nodePath);
                bool isDragging = string.Equals(_draggingNodePath, nodePath, StringComparison.OrdinalIgnoreCase);
                bool isWireHighlighted = _wireHighlightedNodePaths.Contains(nodePath);
                bool isSelected = _selectedRegionId == region.Id;
                bool isLoop = region.IsLoop || _markedRegions.Any(r => r.ParentRegionId == region.Id);

                SKColor fillColor = isWireHighlighted
                    ? new SKColor(255, 140, 0, 65)
                    : isLoop
                        ? new SKColor(142, 68, 173, 28)
                        : isConnected
                            ? new SKColor(46, 204, 113, 45)
                            : new SKColor(52, 152, 219, 45);
                SKColor strokeColor = (isDragging || isWireHighlighted)
                    ? new SKColor(255, 140, 0)
                    : isSelected
                        ? new SKColor(230, 126, 34)
                        : isLoop
                            ? new SKColor(142, 68, 173)
                            : isConnected
                                ? new SKColor(39, 174, 96)
                                : new SKColor(41, 128, 185);

                if (isWireHighlighted) {
                    using var glowPaint = new SKPaint {
                        Color = new SKColor(255, 165, 0, 95),
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = 6f,
                        IsAntialias = true
                    };
                    canvas.DrawRect(rect, glowPaint);
                }

                using var fillPaint = new SKPaint { Color = fillColor, Style = SKPaintStyle.Fill, IsAntialias = true };
                using var borderPaint = new SKPaint {
                    Color = strokeColor,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = isWireHighlighted ? 2.8f : (isSelected || isDragging) ? 2f : 1.5f,
                    PathEffect = isLoop ? SKPathEffect.CreateDash(new[] { 6f, 3f }, 0) : null,
                    IsAntialias = true
                };

                canvas.DrawRect(rect, fillPaint);
                canvas.DrawRect(rect, borderPaint);

                // Label pill positioned just above the top-left or top-right of the marked rectangle
                string labelText = GetRegionDisplayLabel(region);
                SKRect pillRect = GetRegionLabelPillRect(region, rect);

                using var pillBg = new SKPaint { Color = strokeColor, Style = SKPaintStyle.Fill, IsAntialias = true };
                using var pillText = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.DrawRoundRect(pillRect, 2.5f, 2.5f, pillBg);
                canvas.DrawText(labelText, pillRect.Left + 5f, pillRect.Bottom - 3.5f, SKTextAlign.Left, _regionLabelFont, pillText);

                // Connector stub from port to right panel boundary so wire continues seamlessly into SkiaMapperControl
                float portX = rect.Right;
                float portY = rect.MidY;
                if (isConnected || isDragging || isWireHighlighted) {
                    if (isWireHighlighted) {
                        using var stubGlowPaint = new SKPaint {
                            Color = new SKColor(255, 165, 0, 95),
                            StrokeWidth = 7f,
                            Style = SKPaintStyle.Stroke,
                            IsAntialias = true
                        };
                        canvas.DrawLine(portX, portY, controlWidth, portY, stubGlowPaint);
                    }
                    using var stubPaint = new SKPaint {
                        Color = (isDragging || isWireHighlighted) ? new SKColor(255, 140, 0) : new SKColor(46, 204, 113),
                        StrokeWidth = isWireHighlighted ? 3.5f : 2f,
                        Style = SKPaintStyle.Stroke,
                        IsAntialias = true
                    };
                    canvas.DrawLine(portX, portY, controlWidth, portY, stubPaint);
                }

                // Right-edge circular output port handle
                using var portFill = new SKPaint {
                    Color = isWireHighlighted ? new SKColor(255, 140, 0) : SKColors.White,
                    Style = SKPaintStyle.Fill,
                    IsAntialias = true
                };
                using var portStroke = new SKPaint { Color = strokeColor, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f, IsAntialias = true };
                canvas.DrawCircle(portX, portY, isWireHighlighted ? 5f : 4.5f, portFill);
                canvas.DrawCircle(portX, portY, isWireHighlighted ? 5f : 4.5f, portStroke);
            }

            // Live rectangular marquee while user is dragging to mark a new input area
            if (_isDrawingRegion) {
                float left = Math.Min(_regionDrawStart.X, _regionDrawCurrent.X);
                float top = Math.Min(_regionDrawStart.Y, _regionDrawCurrent.Y);
                float right = Math.Max(_regionDrawStart.X, _regionDrawCurrent.X);
                float bottom = Math.Max(_regionDrawStart.Y, _regionDrawCurrent.Y);
                var marquee = new SKRect(left, top, right, bottom);

                using var marqueeFill = new SKPaint { Color = new SKColor(52, 152, 219, 55), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var marqueeStroke = new SKPaint {
                    Color = new SKColor(41, 128, 185),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 1.5f,
                    PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0),
                    IsAntialias = true
                };
                canvas.DrawRect(marquee, marqueeFill);
                canvas.DrawRect(marquee, marqueeStroke);

                string metricsText = FormatMarqueeMetrics(marquee);
                float pillW = _regionLabelFont.MeasureText(metricsText) + 10f;
                float pillH = 16f;
                float pillX = Math.Clamp(marquee.Left, 2f, Math.Max(2f, controlWidth - pillW - 2f));
                float pillTop = marquee.Top - pillH - 2f;
                if (pillTop < HeaderHeight + 2f) {
                    pillTop = marquee.Bottom + 2f;
                }
                var hudRect = new SKRect(pillX, pillTop, pillX + pillW, pillTop + pillH);
                using var hudBg = new SKPaint { Color = new SKColor(30, 41, 59, 220), Style = SKPaintStyle.Fill, IsAntialias = true };
                using var hudText = new SKPaint { Color = SKColors.White, IsAntialias = true };
                canvas.DrawRoundRect(hudRect, 3f, 3f, hudBg);
                canvas.DrawText(metricsText, hudRect.Left + 5f, hudRect.Bottom - 4f, SKTextAlign.Left, _regionLabelFont, hudText);
            }
        }

        private string FormatMarqueeMetrics(SKRect marquee) {
            if (_pdfRenderedPageRect.Width <= 0f || _pdfRenderedPageRect.Height <= 0f) {
                return $"X:{(int)Math.Round(marquee.Left)}, Y:{(int)Math.Round(marquee.Top)}, L:{(int)Math.Round(marquee.Width)}, H:{(int)Math.Round(marquee.Height)}";
            }

            float normX = Math.Clamp((marquee.Left - _pdfRenderedPageRect.Left) / _pdfRenderedPageRect.Width, 0f, 1f);
            float normY = Math.Clamp((marquee.Top - _pdfRenderedPageRect.Top) / _pdfRenderedPageRect.Height, 0f, 1f);
            float normW = Math.Clamp(marquee.Width / _pdfRenderedPageRect.Width, 0f, 1f);
            float normH = Math.Clamp(marquee.Height / _pdfRenderedPageRect.Height, 0f, 1f);
            return FormatRegionMetrics(normX, normY, normW, normH);
        }

        private string FormatRegionMetrics(float normX, float normY, float normW, float normH) {
            float refW = _pdfPagePoints.Width > 0 ? _pdfPagePoints.Width : Math.Max(1f, _pdfRenderedPageRect.Width);
            float refH = _pdfPagePoints.Height > 0 ? _pdfPagePoints.Height : Math.Max(1f, _pdfRenderedPageRect.Height);
            int x = (int)Math.Round(normX * refW);
            int y = (int)Math.Round(normY * refH);
            int len = (int)Math.Round(normW * refW);
            int hgt = (int)Math.Round(normH * refH);
            return $"X:{x}, Y:{y}, L:{len}, H:{hgt}";
        }

        private void DrawPdfFooterBar(SKCanvas canvas, int width, int height) {
            float top = height - PdfFooterHeight;
            var footerRect = new SKRect(0, top, width, height);

            using var bgPaint = new SKPaint { Color = new SKColor(230, 235, 242), Style = SKPaintStyle.Fill };
            using var borderPaint = new SKPaint { Color = new SKColor(180, 190, 205), Style = SKPaintStyle.Stroke, StrokeWidth = 1f };
            using var btnBg = new SKPaint { Color = new SKColor(210, 220, 235), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var btnBorder = new SKPaint { Color = new SKColor(160, 175, 195), Style = SKPaintStyle.Stroke, StrokeWidth = 1f, IsAntialias = true };
            using var textPaint = new SKPaint { Color = new SKColor(45, 55, 75), IsAntialias = true };
            using var mutedTextPaint = new SKPaint { Color = new SKColor(110, 120, 135), IsAntialias = true };

            canvas.DrawRect(footerRect, bgPaint);
            canvas.DrawLine(0, top, width, top, borderPaint);

            float btnW = 22f;
            float btnH = 18f;
            float btnTop = top + ((PdfFooterHeight - btnH) / 2f);
            _pdfPrevPageRect = new SKRect(6f, btnTop, 6f + btnW, btnTop + btnH);
            _pdfNextPageRect = new SKRect(_pdfPrevPageRect.Right + 4f, btnTop, _pdfPrevPageRect.Right + 4f + btnW, btnTop + btnH);

            canvas.DrawRoundRect(_pdfPrevPageRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(_pdfPrevPageRect, 3f, 3f, btnBorder);
            canvas.DrawText("<", _pdfPrevPageRect.MidX, _pdfPrevPageRect.MidY + 4f, SKTextAlign.Center, _footerFont,
                _pdfPreviewPageIndex > 0 ? textPaint : mutedTextPaint);

            canvas.DrawRoundRect(_pdfNextPageRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(_pdfNextPageRect, 3f, 3f, btnBorder);
            canvas.DrawText(">", _pdfNextPageRect.MidX, _pdfNextPageRect.MidY + 4f, SKTextAlign.Center, _footerFont,
                _pdfPreviewPageIndex < _pdfPageCount - 1 ? textPaint : mutedTextPaint);

            string pageText = _pdfPageCount > 0 ? $"Pg {_pdfPreviewPageIndex + 1}/{_pdfPageCount}" : "Pg 0/0";
            canvas.DrawText(pageText, _pdfNextPageRect.Right + 6f, top + 18f, SKTextAlign.Left, _footerFont, textPaint);

            // Zoom controls on the right side of the footer: [-][100%][+]
            float zoomBtnW = 20f;
            float resetBtnW = 40f;
            _pdfZoomInRect = new SKRect(width - 6f - zoomBtnW, btnTop, width - 6f, btnTop + btnH);
            _pdfZoomResetRect = new SKRect(_pdfZoomInRect.Left - 3f - resetBtnW, btnTop, _pdfZoomInRect.Left - 3f, btnTop + btnH);
            _pdfZoomOutRect = new SKRect(_pdfZoomResetRect.Left - 3f - zoomBtnW, btnTop, _pdfZoomResetRect.Left - 3f, btnTop + btnH);

            canvas.DrawRoundRect(_pdfZoomOutRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(_pdfZoomOutRect, 3f, 3f, btnBorder);
            canvas.DrawText("-", _pdfZoomOutRect.MidX, _pdfZoomOutRect.MidY + 4f, SKTextAlign.Center, _footerFont,
                _pdfZoom > PdfMinZoom + 0.01f ? textPaint : mutedTextPaint);

            canvas.DrawRoundRect(_pdfZoomResetRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(_pdfZoomResetRect, 3f, 3f, btnBorder);
            canvas.DrawText($"{Math.Round(_pdfZoom * 100f)}%", _pdfZoomResetRect.MidX, _pdfZoomResetRect.MidY + 4f, SKTextAlign.Center, _footerFont, textPaint);

            canvas.DrawRoundRect(_pdfZoomInRect, 3f, 3f, btnBg);
            canvas.DrawRoundRect(_pdfZoomInRect, 3f, 3f, btnBorder);
            canvas.DrawText("+", _pdfZoomInRect.MidX, _pdfZoomInRect.MidY + 4f, SKTextAlign.Center, _footerFont,
                _pdfZoom < PdfMaxZoom - 0.01f ? textPaint : mutedTextPaint);

            float pageTextEnd = _pdfNextPageRect.Right + 6f + _footerFont.MeasureText(pageText) + 8f;
            var selectedRegion = _selectedRegionId.HasValue
                ? _markedRegions.FirstOrDefault(r => r.Id == _selectedRegionId.Value)
                : null;

            string statusText;
            if (_isDrawingRegion) {
                var liveMarquee = new SKRect(
                    Math.Min(_regionDrawStart.X, _regionDrawCurrent.X),
                    Math.Min(_regionDrawStart.Y, _regionDrawCurrent.Y),
                    Math.Max(_regionDrawStart.X, _regionDrawCurrent.X),
                    Math.Max(_regionDrawStart.Y, _regionDrawCurrent.Y));
                statusText = $"Marking: {FormatMarqueeMetrics(liveMarquee)}";
            } else if (selectedRegion != null) {
                string metrics = FormatRegionMetrics(selectedRegion.NormalizedX, selectedRegion.NormalizedY, selectedRegion.NormalizedWidth, selectedRegion.NormalizedHeight);
                string extracted = string.IsNullOrWhiteSpace(selectedRegion.ExtractedText) ? "(empty)" : selectedRegion.ExtractedText.Replace("\r", " ").Replace("\n", " ");
                statusText = $"{selectedRegion.Name} [{metrics}]: {extracted}";
            } else {
                statusText = "Drag PDF to mark field • Wheel to zoom";
            }

            SKRect statusClip = new SKRect(pageTextEnd, top, _pdfZoomOutRect.Left - 6f, height);
            if (statusClip.Width > 10f) {
                canvas.Save();
                canvas.ClipRect(statusClip);
                canvas.DrawText(statusText, pageTextEnd, top + 18f, SKTextAlign.Left, _footerFont, selectedRegion != null ? textPaint : mutedTextPaint);
                canvas.Restore();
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
            }
            float contentCenterY = currentY + (nodeHeight / 2f);
            node.LastRenderedY = contentCenterY;
            node.LastRenderedHeight = nodeHeight;
            _sourceNodeYCache[currentPath] = contentCenterY;

            float screenRowTop = HeaderHeight + 8f + sourceVirtualScrollY + currentY;
            SKRect rowRect = new SKRect(4f, screenRowTop, Width - 12f, screenRowTop + nodeHeight);

            canvas.Save();
            canvas.ClipRect(rowRect);
            canvas.DrawRoundRect(rowRect, 2f, 2f, nodeBoxPaint);
            canvas.DrawRoundRect(rowRect, 2f, 2f, nodeBorderPaint);

            if (isConnected) {
                using var accentPaint = new SKPaint { Color = new SKColor(46, 204, 113), Style = SKPaintStyle.Fill };
                canvas.DrawRect(new SKRect(rowRect.Left, rowRect.Top, rowRect.Left + 3.5f, rowRect.Bottom), accentPaint);
            }

            string expandGlyph = node.Children.Count > 0 ? (node.IsExpanded ? "▼ " : "► ") : "  ";
            float textStartX = 4f + 6f + (currentDepth * indentSpacing);
            canvas.DrawText($"{expandGlyph}{node.Name}", textStartX, screenRowTop + 16f, SKTextAlign.Left, font, textPaint);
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
            this.Focus();

            // 1. Header Button Actions
            if (e.Y <= HeaderHeight) {
                if (sourceFileViewRect.Contains(e.X, e.Y)) {
                    OpenSourceViewer();
                    return;
                }
                if (sourceFileEllipsisRect.Contains(e.X, e.Y)) {
                    BrowseSourceFile();
                    return;
                }
                if (sourceFileEditRect.Contains(e.X, e.Y)) {
                    EditSourceSchema();
                    return;
                }
                if (sourceFindRect.Contains(e.X, e.Y)) {
                    ShowFindDialog();
                    return;
                }
                if (sourceHelpRect.Contains(e.X, e.Y)) {
                    HelpNotePopup.ShowHelp(
                        this,
                        sourceHelpRect,
                        "Source Panel",
                        "Load a source specimen document (XML, XSD, EDI/X12, or PDF) to map data from.\r\n\r\n" +
                        "• XML/XSD/EDI: Drag from any element or attribute onto a functoid or destination node.\r\n" +
                        "• PDF: Click and drag to mark fields, tables, or repeating loops, then drag from a region's right-edge port.");
                    return;
                }
                if (!sourceCollapseRect.IsEmpty && sourceCollapseRect.Contains(e.X, e.Y)) {
                    SkiaMapperControl.ToggleTreeCollapse(_sourceRoot);
                    sourceVirtualScrollY = 0f;
                    maxSourceContentHeight = SkiaMapperControl.PopulateNodeYCache(_sourceRoot, _sourceNodeYCache);
                    Invalidate();
                    this.Parent?.Invalidate();
                    return;
                }
                return;
            }

            if (IsPdfOnlyMode) {
                HandlePdfCanvasMouseDown(e);
                return;
            }

            float viewableHeight = GetTreeViewableHeight(Height);

            // Ignore tree clicks inside the PDF preview pane
            if (HasActivePdfPreview && e.Y >= Height - PdfPreviewPaneHeight) {
                return;
            }

            // 2. Scrollbar Dragging
            if (maxSourceContentHeight > viewableHeight) {
                float scrollbarWidth = 5f;
                float trackLeft = Width - scrollbarWidth - 4f;
                float trackTop = HeaderHeight + 4f;
                float trackHeight = viewableHeight - 8f;
                SKRect trackHitRect = new SKRect(trackLeft - 4f, trackTop, Width, trackTop + trackHeight);
                if (trackHitRect.Contains(e.X, e.Y)) {
                    isDraggingSourceScrollbar = true;
                    scrollbarDragStartY = e.Y;
                    scrollbarDragStartScrollY = sourceVirtualScrollY;
                    Capture = true;
                    return;
                }
            }

            // 3. Tree Chevron Toggling & Wire Drag Initiation
            float contentMouseY = e.Y - (HeaderHeight + 8f + sourceVirtualScrollY);
            if (_sourceRoot != null) {
                float traversalY = 0f;
                if (SkiaMapperControl.TryToggleNodeExpansion(_sourceRoot, contentMouseY, e.X, 4f, 0, ref traversalY)) {
                    Invalidate();
                    return;
                }

                string matchedPath = string.Empty;
                if (SkiaMapperControl.FindNodePathAtPosition(_sourceRoot, contentMouseY, "", ref matchedPath)) {
                    if (_sourceNodeYCache.TryGetValue(matchedPath, out float contentY)) {
                        float screenY = HeaderHeight + 8f + sourceVirtualScrollY + contentY;
                        NodeDragStarted?.Invoke(this, (matchedPath, new SKPoint(Width, screenY)));
                        if (this.Parent != null) this.Parent.Capture = true;
                    }
                }
            }
        }

        private void HandlePdfCanvasMouseDown(MouseEventArgs e) {
            if (e.Y >= Height - PdfFooterHeight) {
                if (e.Button == MouseButtons.Left) {
                    if (_pdfPrevPageRect.Contains(e.X, e.Y) && _pdfPreviewPageIndex > 0) {
                        DisplayPdfPreview(_sourcePath, _pdfPreviewPageIndex - 1);
                    } else if (_pdfNextPageRect.Contains(e.X, e.Y) && _pdfPreviewPageIndex < _pdfPageCount - 1) {
                        DisplayPdfPreview(_sourcePath, _pdfPreviewPageIndex + 1);
                    } else if (_pdfZoomOutRect.Contains(e.X, e.Y)) {
                        SetPdfZoom(_pdfZoom - PdfZoomStep);
                    } else if (_pdfZoomResetRect.Contains(e.X, e.Y)) {
                        SetPdfZoom(1.0f);
                    } else if (_pdfZoomInRect.Contains(e.X, e.Y)) {
                        SetPdfZoom(_pdfZoom + PdfZoomStep);
                    }
                }
                return;
            }

            if (e.Button == MouseButtons.Middle && _pdfZoom > PdfMinZoom + 0.01f) {
                _isPanningPdf = true;
                _pdfPanStartMouse = e.Location;
                _pdfPanStartX = _pdfPanX;
                _pdfPanStartY = _pdfPanY;
                Capture = true;
                Cursor = Cursors.SizeAll;
                return;
            }

            var hitRegion = HitTestMarkedRegion(e.X, e.Y);

            if (e.Button == MouseButtons.Right) {
                if (hitRegion != null) {
                    _selectedRegionId = hitRegion.Id;
                    _contextRegionId = hitRegion.Id;
                    Invalidate();
                    _regionContextMenu?.Show(this, e.Location);
                }
                return;
            }

            if (e.Button != MouseButtons.Left) return;

            var hitLabelRegion = HitTestMarkedRegionLabel(e.X, e.Y);
            if (hitLabelRegion != null) {
                hitLabelRegion.LabelOnRight = !hitLabelRegion.LabelOnRight;
                _selectedRegionId = hitLabelRegion.Id;
                MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
                _drawingParentRegionId = null;
                Invalidate();
                return;
            }

            if (hitRegion != null) {
                bool startChildDraw = false;
                if (!IsPointOnRegionPort(hitRegion, e.X, e.Y)) {
                    bool altHeld = (ModifierKeys & Keys.Alt) == Keys.Alt;
                    if (_drawingParentRegionId.HasValue) {
                        startChildDraw = true;
                    } else if (hitRegion.IsLoop && !hitRegion.ParentRegionId.HasValue) {
                        _drawingParentRegionId = hitRegion.Id;
                        startChildDraw = true;
                    } else if (altHeld && !hitRegion.ParentRegionId.HasValue) {
                        hitRegion.IsLoop = true;
                        _drawingParentRegionId = hitRegion.Id;
                        MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
                        startChildDraw = true;
                    }
                }

                if (startChildDraw) {
                    _selectedRegionId = hitRegion.Id;
                    _isDrawingRegion = true;
                    _regionDrawStart = ClampToPdfPage(new SKPoint(e.X, e.Y));
                    _regionDrawCurrent = _regionDrawStart;
                    Capture = true;
                    Invalidate();
                    return;
                }

                _selectedRegionId = hitRegion.Id;
                string nodePath = hitRegion.ToNodePath();
                _draggingNodePath = nodePath;
                SKRect rect = GetRegionScreenRect(hitRegion);

                NodeDragStarted?.Invoke(this, (nodePath, new SKPoint(Width, rect.MidY)));
                if (this.Parent != null) this.Parent.Capture = true;
                _drawingParentRegionId = null;
                Invalidate();
                return;
            }

            if (_pdfRenderedPageRect.Contains(e.X, e.Y)) {
                _drawingParentRegionId = null;
                _selectedRegionId = null;
                _isDrawingRegion = true;
                _regionDrawStart = ClampToPdfPage(new SKPoint(e.X, e.Y));
                _regionDrawCurrent = _regionDrawStart;
                Capture = true;
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);

            if (IsPdfOnlyMode) {
                if (_isPanningPdf) {
                    _pdfPanX = _pdfPanStartX + (e.X - _pdfPanStartMouse.X);
                    _pdfPanY = _pdfPanStartY + (e.Y - _pdfPanStartMouse.Y);
                    _pdfRenderedPageRect = ComputePdfRenderedPageRect(Width, Height);
                    Cursor = Cursors.SizeAll;
                    Invalidate();
                    this.Parent?.Invalidate();
                    return;
                }

                if (_isDrawingRegion) {
                    _regionDrawCurrent = ClampToPdfPage(new SKPoint(e.X, e.Y));
                    Cursor = Cursors.Cross;
                    Invalidate();
                    return;
                }

                if (HitTestMarkedRegionLabel(e.X, e.Y) != null ||
                    HitTestMarkedRegion(e.X, e.Y) != null ||
                    _pdfPrevPageRect.Contains(e.X, e.Y) ||
                    _pdfNextPageRect.Contains(e.X, e.Y) ||
                    _pdfZoomOutRect.Contains(e.X, e.Y) ||
                    _pdfZoomResetRect.Contains(e.X, e.Y) ||
                    _pdfZoomInRect.Contains(e.X, e.Y)) {
                    Cursor = Cursors.Hand;
                } else if (_pdfRenderedPageRect.Contains(e.X, e.Y)) {
                    Cursor = Cursors.Cross;
                } else {
                    Cursor = Cursors.Default;
                }
                return;
            }

            if (isDraggingSourceScrollbar) {
                float trackHeight = GetTreeViewableHeight(Height) - 8f;
                float updatedScrollY = SkiaMapperControl.ComputeDragScrollY(
                    sourceVirtualScrollY,
                    scrollbarDragStartScrollY,
                    scrollbarDragStartY,
                    e.Y,
                    trackHeight,
                    maxSourceContentHeight);
                if (updatedScrollY != sourceVirtualScrollY) {
                    sourceVirtualScrollY = updatedScrollY;
                    Invalidate();
                    this.Parent?.Invalidate();
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) {
            base.OnMouseUp(e);

            if (_isPanningPdf) {
                _isPanningPdf = false;
                Capture = false;
                Cursor = Cursors.Default;
                return;
            }

            if (_isDrawingRegion) {
                _isDrawingRegion = false;
                Capture = false;
                _regionDrawCurrent = ClampToPdfPage(new SKPoint(e.X, e.Y));

                float left = Math.Min(_regionDrawStart.X, _regionDrawCurrent.X);
                float top = Math.Min(_regionDrawStart.Y, _regionDrawCurrent.Y);
                float width = Math.Abs(_regionDrawCurrent.X - _regionDrawStart.X);
                float height = Math.Abs(_regionDrawCurrent.Y - _regionDrawStart.Y);

                if (width >= 8f && height >= 8f && _pdfRenderedPageRect.Width > 0 && _pdfRenderedPageRect.Height > 0) {
                    var region = new PdfMarkedRegion {
                        Id = Guid.NewGuid(),
                        Name = GenerateUniqueFieldName(),
                        PageNumber = _pdfPreviewPageIndex + 1,
                        ParentRegionId = _drawingParentRegionId,
                        NormalizedX = Math.Clamp((left - _pdfRenderedPageRect.Left) / _pdfRenderedPageRect.Width, 0f, 1f),
                        NormalizedY = Math.Clamp((top - _pdfRenderedPageRect.Top) / _pdfRenderedPageRect.Height, 0f, 1f),
                        NormalizedWidth = Math.Clamp(width / _pdfRenderedPageRect.Width, 0f, 1f),
                        NormalizedHeight = Math.Clamp(height / _pdfRenderedPageRect.Height, 0f, 1f)
                    };

                    if (_drawingParentRegionId.HasValue) {
                        var parent = _markedRegions.FirstOrDefault(r => r.Id == _drawingParentRegionId.Value);
                        if (parent != null) {
                            parent.IsLoop = true;
                        }
                    }

                    using (new WaitCursorScope()) {
                        try {
                            region.ExtractedText = _pdfAdapter.ExtractTextFromRegion(_sourcePath, region, out bool isMultiColumn);
                            if (isMultiColumn && !region.ParentRegionId.HasValue) {
                                region.IsTable = true;
                                region.Name = GenerateUniqueTableName();
                            }
                        } catch (Exception ex) {
                            MainForm.LogSink?.Invoke($"PDF text extraction failed for {region.Name}: {ex.Message}", "WARN", nameof(OnMouseUp));
                        }
                    }

                    _markedRegions.Add(region);
                    _selectedRegionId = region.Id;
                    MarkedRegionAdded?.Invoke(this, region);
                    MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);

                    string metrics = FormatRegionMetrics(region.NormalizedX, region.NormalizedY, region.NormalizedWidth, region.NormalizedHeight);
                    MainForm.LogSink?.Invoke(
                        $"Marked PDF input field '{region.Name}' (Pg {region.PageNumber}, {metrics}): \"{region.ExtractedText}\"",
                        "INFO",
                        nameof(OnMouseUp));
                }

                _drawingParentRegionId = null;
                Invalidate();
                return;
            }

            if (isDraggingSourceScrollbar) {
                isDraggingSourceScrollbar = false;
                Capture = false;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e) {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == Keys.F) {
                ShowFindDialog();
                e.Handled = true;
                return;
            }
            if (IsPdfOnlyMode && e.KeyCode == Keys.Delete && _selectedRegionId.HasValue) {
                RemoveMarkedRegion(_selectedRegionId.Value);
                e.Handled = true;
            }
        }

        private void ShowFindDialog() {
            if (_findDialog == null || _findDialog.IsDisposed) {
                _findDialog = new SchemaFindDialog(
                    "Find in Source",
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

            if (IsPdfOnlyMode) {
                var regionMatches = _markedRegions
                    .Where(r => (!string.IsNullOrEmpty(r.Name) && r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                                (!string.IsNullOrEmpty(r.ExtractedText) && r.ExtractedText.Contains(query, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                _orderedSearchMatches = regionMatches.Select(r => r.ToNodePath()).ToList();
                _searchMatches.Clear();
                foreach (var path in _orderedSearchMatches) {
                    _searchMatches.Add(path);
                }

                if (regionMatches.Count == 0) {
                    _activeSearchMatchPath = null;
                    _activeSearchIndex = -1;
                    Invalidate();
                    return (-1, 0);
                }

                _activeSearchIndex = resetIndex || _activeSearchIndex < 0
                    ? 0
                    : (_activeSearchIndex + 1) % regionMatches.Count;
                var matchedRegion = regionMatches[_activeSearchIndex];
                _activeSearchMatchPath = matchedRegion.ToNodePath();
                _selectedRegionId = matchedRegion.Id;

                if (matchedRegion.PageNumber - 1 != _pdfPreviewPageIndex && matchedRegion.PageNumber >= 1) {
                    DisplayPdfPreview(_sourcePath, matchedRegion.PageNumber - 1);
                } else {
                    Invalidate();
                }
                this.Parent?.Invalidate();
                return (_activeSearchIndex, regionMatches.Count);
            }

            _orderedSearchMatches = SchemaFindDialog.FindMatchingTreePaths(_sourceRoot, query);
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

            RebuildSourceNodeYCache();
            if (_sourceNodeYCache.TryGetValue(_activeSearchMatchPath, out float contentY)) {
                float viewableHeight = GetTreeViewableHeight(Height);
                sourceVirtualScrollY = SchemaFindDialog.ComputeScrollToNodeY(contentY, viewableHeight, maxSourceContentHeight);
            }

            Invalidate();
            this.Parent?.Invalidate();
            return (_activeSearchIndex, _orderedSearchMatches.Count);
        }

        private void RebuildSourceNodeYCache() {
            maxSourceContentHeight = SkiaMapperControl.PopulateNodeYCache(_sourceRoot, _sourceNodeYCache);
        }

        private void ClearSearchHighlights() {
            _searchMatches.Clear();
            _orderedSearchMatches.Clear();
            _activeSearchMatchPath = null;
            _activeSearchIndex = -1;
            Invalidate();
        }

        private string GenerateUniqueFieldName() {
            int index = 1;
            while (_markedRegions.Any(r => string.Equals(r.Name, $"Field_{index}", StringComparison.OrdinalIgnoreCase))) {
                index++;
            }
            return $"Field_{index}";
        }

        private string GenerateUniqueTableName() {
            int index = 1;
            while (_markedRegions.Any(r => string.Equals(r.Name, $"Table_{index:D2}", StringComparison.OrdinalIgnoreCase))) {
                index++;
            }
            return $"Table_{index:D2}";
        }

        private void ToggleContextRegionLoop() {
            if (!_contextRegionId.HasValue) return;
            var region = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId.Value);
            if (region == null || region.ParentRegionId.HasValue) return;

            region.IsLoop = !region.IsLoop;
            MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            this.Parent?.Invalidate();
        }

        private void PromoteContextRegionToTable() {
            if (!_contextRegionId.HasValue) return;
            var region = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId.Value);
            if (region == null || region.IsTable || region.ParentRegionId.HasValue) return;

            region.IsTable = true;
            if (string.IsNullOrWhiteSpace(region.Name) ||
                region.Name.StartsWith("Field_", StringComparison.OrdinalIgnoreCase)) {
                region.Name = GenerateUniqueTableName();
            }

            using (new WaitCursorScope()) {
                try {
                    region.ExtractedText = _pdfAdapter.ExtractTextFromRegion(_sourcePath, region, out _);
                } catch (Exception ex) {
                    MainForm.LogSink?.Invoke($"PDF table extraction failed for {region.Name}: {ex.Message}", "WARN", nameof(PromoteContextRegionToTable));
                }
            }

            MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
            MainForm.LogSink?.Invoke($"Promoted PDF field '{region.Name}' to Table", "INFO", nameof(PromoteContextRegionToTable));
            Invalidate();
            this.Parent?.Invalidate();
        }

        private void RemoveMarkedRegion(Guid regionId) {
            var region = _markedRegions.FirstOrDefault(r => r.Id == regionId);
            if (region == null) return;

            var childRegions = _markedRegions.Where(r => r.ParentRegionId == regionId).ToList();
            foreach (var child in childRegions) {
                _markedRegions.Remove(child);
                if (_selectedRegionId == child.Id) _selectedRegionId = null;
                if (_contextRegionId == child.Id) _contextRegionId = null;
                MarkedRegionRemoved?.Invoke(this, child);
            }

            _markedRegions.Remove(region);
            if (_selectedRegionId == regionId) _selectedRegionId = null;
            if (_contextRegionId == regionId) _contextRegionId = null;

            MarkedRegionRemoved?.Invoke(this, region);
            MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
            Invalidate();
            this.Parent?.Invalidate();
        }

        private void RenameContextRegion() {
            if (!_contextRegionId.HasValue) return;
            var region = _markedRegions.FirstOrDefault(r => r.Id == _contextRegionId.Value);
            if (region == null) return;

            string? updatedName = PromptForFieldName(region.Name);
            if (!string.IsNullOrWhiteSpace(updatedName)) {
                region.Name = updatedName.Trim();
                MarkedRegionsChanged?.Invoke(this, EventArgs.Empty);
                Invalidate();
                this.Parent?.Invalidate();
            }
        }

        private string? PromptForFieldName(string currentName) {
            using var dialog = new Form {
                Text = "Rename Input Field",
                Width = 340,
                Height = 145,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MaximizeBox = false,
                MinimizeBox = false
            };

            var label = new Label { Left = 12, Top = 12, Width = 300, Text = "Input field name:" };
            var textBox = new TextBox { Left = 12, Top = 36, Width = 298, Text = currentName };
            var okButton = new Button { Text = "OK", Left = 152, Width = 75, Top = 70, DialogResult = DialogResult.OK };
            var cancelButton = new Button { Text = "Cancel", Left = 235, Width = 75, Top = 70, DialogResult = DialogResult.Cancel };

            dialog.Controls.Add(label);
            dialog.Controls.Add(textBox);
            dialog.Controls.Add(okButton);
            dialog.Controls.Add(cancelButton);
            dialog.AcceptButton = okButton;
            dialog.CancelButton = cancelButton;

            return dialog.ShowDialog(this) == DialogResult.OK ? textBox.Text : null;
        }

        private void OpenSourceViewer() {
            if (!string.IsNullOrEmpty(_sourcePath) && File.Exists(_sourcePath)) {
                var viewerForm = new OutputViewerForm(_sourcePath, "Input schema");
                viewerForm.Show(this.FindForm());
            } else {
                MessageBox.Show("Source file path is not set or file does not exist.", "File Not Found", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void BrowseSourceFile() {
            string filter = "All Supported Documents (*.xml;*.edi;*.txt;*.pdf)|*.xml;*.edi;*.txt;*.pdf|XML & EDI Files (*.xml;*.edi;*.txt)|*.xml;*.edi;*.txt|PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*";

            using var ofd = new OpenFileDialog { Filter = filter, Title = "Select Source Document" };
            if (ofd.ShowDialog() == DialogResult.OK) {
                string filePath = ofd.FileName;

                if (filePath.EndsWith(".edi", StringComparison.OrdinalIgnoreCase) || filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) {
                    try {
                        string? convertedXmlPath = MainForm.ConvertEdiFileToXml(filePath, nameof(BrowseSourceFile));
                        if (convertedXmlPath != null) {
                            filePath = convertedXmlPath;
                        }
                    } catch (Exception ex) {
                        MainForm.LogSink?.Invoke($"Failed to parse EDI file '{filePath}': {ex.Message}", "WARN", nameof(BrowseSourceFile));
                    }
                }

                try {
                    LoadSourceDocumentSchema(filePath);
                } catch (Exception ex) {
                    MessageBox.Show($"Failed to load source document:\n{ex.Message}", "Schema Load Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    _sourceRoot = null;
                    DisplayPdfPreview(string.Empty);
                    Invalidate();
                }
            }
        }

        private void EditSourceSchema() {
            if (!string.IsNullOrEmpty(_sourcePath) && File.Exists(_sourcePath)) {
                string ext = Path.GetExtension(_sourcePath).ToLower();
                if (ext == ".pdf") {
                    MessageBox.Show("Direct source editing is not available for binary PDF documents.", "PDF Source", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                string xmlContent = File.ReadAllText(_sourcePath);
                MainForm.LogSink?.Invoke($"Loaded source schema for editing: {_sourcePath}", "INFO", nameof(EditSourceSchema));
                using var editor = new EditorDialog(xmlContent, "Source XML Schema");
                if (editor.ShowDialog() == DialogResult.OK) {
                    File.WriteAllText(_sourcePath, editor.ScriptContent);
                    MainForm.LogSink?.Invoke($"Saved source schema: {_sourcePath}", "INFO", nameof(EditSourceSchema));
                    var plugin = _plugins.FirstOrDefault(p => p.CanHandle(_sourcePath)) ?? _plugins.First();
                    _sourceRoot = plugin.ParseSchema(_sourcePath);
                    SourceSchemaReloaded?.Invoke(this, EventArgs.Empty);
                    Invalidate();
                }
            }
        }

        public SchemaNode? LoadSourceDocumentSchema(string filePath, int pageIndex = 0) {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                DisplayPdfPreview(string.Empty);
                return null;
            }

            using var waitCursor = new WaitCursorScope();
            var plugin = _plugins.FirstOrDefault(p => p.CanHandle(filePath));
            if (plugin == null) {
                throw new NotSupportedException($"No source adapter registered for file: {filePath}");
            }

            _activePlugin = plugin;
            _sourcePath = filePath;
            MainForm.SourcePath = filePath;
            _sourceRoot = plugin.ParseSchema(filePath);
            _sourceNodeYCache.Clear();
            _markedRegions.Clear();
            _selectedRegionId = null;
            sourceVirtualScrollY = 0f;

            DisplayPdfPreview(filePath, pageIndex);
            MainForm.LogSink?.Invoke($"Loaded source document: {filePath}", "INFO", nameof(LoadSourceDocumentSchema));

            SourcePathChanged?.Invoke(this, filePath);
            SourceSchemaReloaded?.Invoke(this, EventArgs.Empty);
            Invalidate();

            return _sourceRoot;
        }
    }
}
