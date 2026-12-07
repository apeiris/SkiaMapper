using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using iText.Kernel.Pdf.Canvas.Parser.Data;
using iText.Kernel.Pdf.Canvas.Parser.Listener;
using SkiaMapper.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace SkiaMapper.Adapters {
    public class PdfDocumentSourceAdapter : ISourceDocumentPlugin {
        public string FormatName => "PDF Document Adapter";
        public string FileFilter => "PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*";

        public bool CanHandle(string filePath) {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            return Path.GetExtension(filePath).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        }

        public SchemaNode? ParseSchema(string filePath) {
            // Returning null keeps SourceSchemaControl in PDF canvas mode so the user
            // can mark rectangular input regions directly on the rendered PDF pages.
            return null;
        }

        /// <summary>
        /// Extracts text falling inside a single marked rectangular region on a PDF page.
        /// </summary>
        public string ExtractTextFromRegion(string filePath, PdfMarkedRegion region) {
            return ExtractTextFromRegion(filePath, region, out _);
        }

        /// <summary>
        /// Extracts text falling inside a single marked rectangular region and reports whether
        /// the extracted layout spans multiple horizontal columns (table-like).
        /// </summary>
        public string ExtractTextFromRegion(string filePath, PdfMarkedRegion region, out bool isMultiColumn) {
            isMultiColumn = false;
            if (region == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return string.Empty;
            }

            var pageCharsCache = CollectCharactersByPage(filePath, new[] { region });
            if (!pageCharsCache.TryGetValue(region.PageNumber, out var chars) || chars.Count == 0) {
                return string.Empty;
            }

            var lines = ExtractVisualLinesInNormalizedRect(chars, region);
            if (lines.Count == 0) return string.Empty;

            isMultiColumn = HasMultipleColumns(lines);
            if ((isMultiColumn || region.IsTable) && !region.ParentRegionId.HasValue) {
                return BuildTableXElement(lines).ToString();
            }

            return JoinVisualLines(lines);
        }

        /// <summary>
        /// Extracts text for all marked regions in a single pass per referenced PDF page.
        /// </summary>
        public Dictionary<Guid, string> ExtractTextFromRegions(string filePath, IEnumerable<PdfMarkedRegion> regions) {
            var extracted = new Dictionary<Guid, string>();
            if (regions == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return extracted;
            }

            var regionList = regions.Where(r => r != null).ToList();
            if (regionList.Count == 0) {
                return extracted;
            }

            using var pdfReader = new PdfReader(filePath);
            using var pdfDoc = new PdfDocument(pdfReader);
            int totalPages = pdfDoc.GetNumberOfPages();

            foreach (var pageGroup in regionList.GroupBy(r => r.PageNumber)) {
                int pageNum = pageGroup.Key;
                if (pageNum < 1 || pageNum > totalPages) {
                    foreach (var region in pageGroup) {
                        extracted[region.Id] = string.Empty;
                    }
                    continue;
                }

                var page = pdfDoc.GetPage(pageNum);
                var cropBox = page.GetCropBox();
                int rotation = ((page.GetRotation() % 360) + 360) % 360;

                var collector = new VisualCharacterCollector(cropBox, rotation);
                var processor = new PdfCanvasProcessor(collector);
                processor.ProcessPageContent(page);

                foreach (var region in pageGroup) {
                    extracted[region.Id] = ExtractTextInsideNormalizedRect(collector.Characters, region);
                }
            }

            return extracted;
        }

        /// <summary>
        /// Produces the source XML payload consumed by XSLT transformations for PDF inputs,
        /// embedding extracted values for every marked rectangular region under MarkedFields.
        /// </summary>
        public string BuildMarkedFieldsXml(
            string filePath,
            IEnumerable<PdfMarkedRegion> regions,
            bool includeDocumentContent = true) {
            var regionList = regions?.Where(r => r != null).ToList() ?? new List<PdfMarkedRegion>();
            var childrenByParent = regionList
                .Where(r => r.ParentRegionId.HasValue)
                .GroupBy(r => r.ParentRegionId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());

            var pageCharsCache = CollectCharactersByPage(filePath, regionList);

            var rootElement = new XElement("PdfDocument");
            var markedFieldsElement = new XElement("MarkedFields");

            foreach (var region in regionList.Where(r => !r.ParentRegionId.HasValue)) {
                pageCharsCache.TryGetValue(region.PageNumber, out var pageChars);
                pageChars ??= new List<VisualChar>();

                bool hasChildren = childrenByParent.TryGetValue(region.Id, out var childRegions) && childRegions.Count > 0;
                if (region.IsLoop || hasChildren) {
                    var rows = ExtractVisualLinesInNormalizedRect(pageChars, region);
                    var loopElem = new XElement("Field",
                        new XAttribute("Id", region.Id.ToString()),
                        new XAttribute("Name", region.Name ?? string.Empty),
                        new XAttribute("Page", region.PageNumber),
                        new XAttribute("IsLoop", "true"));

                    for (int rowIdx = 0; rowIdx < rows.Count; rowIdx++) {
                        var rowChars = rows[rowIdx];
                        var rowElem = new XElement("Row", new XAttribute("Index", rowIdx + 1));

                        if (hasChildren) {
                            foreach (var child in childRegions!) {
                                float cLeft = child.NormalizedX;
                                float cRight = child.NormalizedX + child.NormalizedWidth;
                                var cellChars = rowChars
                                    .Where(c => c.VisualX >= cLeft && c.VisualX <= cRight)
                                    .ToList();
                                string cellValue = JoinVisualLineChars(cellChars);

                                rowElem.Add(new XElement("Field",
                                    new XAttribute("Id", child.Id.ToString()),
                                    new XAttribute("Name", child.Name ?? string.Empty),
                                    cellValue));
                            }
                        } else {
                            rowElem.Value = JoinVisualLineChars(rowChars);
                        }

                        loopElem.Add(rowElem);
                    }

                    markedFieldsElement.Add(loopElem);
                } else {
                    var lines = pageChars.Count > 0
                        ? ExtractVisualLinesInNormalizedRect(pageChars, region)
                        : new List<List<VisualChar>>();
                    bool isTableRegion = region.IsTable ||
                        (region.Name?.StartsWith("Table_", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        HasMultipleColumns(lines);

                    if (isTableRegion && lines.Count > 0) {
                        markedFieldsElement.Add(new XElement("Field",
                            new XAttribute("Id", region.Id.ToString()),
                            new XAttribute("Name", region.Name ?? string.Empty),
                            new XAttribute("Page", region.PageNumber),
                            new XAttribute("IsTable", "true"),
                            BuildTableXElement(lines)));
                    } else {
                        string value = lines.Count > 0
                            ? JoinVisualLines(lines)
                            : (region.ExtractedText ?? string.Empty);

                        markedFieldsElement.Add(new XElement("Field",
                            new XAttribute("Id", region.Id.ToString()),
                            new XAttribute("Name", region.Name ?? string.Empty),
                            new XAttribute("Page", region.PageNumber),
                            value));
                    }
                }
            }

            rootElement.Add(markedFieldsElement);

            if (includeDocumentContent && !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath)) {
                try {
                    string fullXml = PdfSourcePlugin.GetPdfContentAsXmlString(filePath);
                    var parsedFull = XDocument.Parse(fullXml);
                    var docContent = parsedFull.Root?.Element("DocumentContent");
                    if (docContent != null) {
                        rootElement.Add(new XElement(docContent));
                    }
                } catch {
                    // Keep MarkedFields usable even if heuristic DocumentContent extraction fails
                }
            }

            var xDoc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), rootElement);
            return xDoc.ToString();
        }

        private static Dictionary<int, List<VisualChar>> CollectCharactersByPage(
            string filePath,
            IReadOnlyCollection<PdfMarkedRegion> regions) {
            var result = new Dictionary<int, List<VisualChar>>();
            if (regions.Count == 0 || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return result;
            }

            using var pdfReader = new PdfReader(filePath);
            using var pdfDoc = new PdfDocument(pdfReader);
            int totalPages = pdfDoc.GetNumberOfPages();

            foreach (int pageNum in regions.Select(r => r.PageNumber).Distinct()) {
                if (pageNum < 1 || pageNum > totalPages) continue;

                var page = pdfDoc.GetPage(pageNum);
                var cropBox = page.GetCropBox();
                int rotation = ((page.GetRotation() % 360) + 360) % 360;

                var collector = new VisualCharacterCollector(cropBox, rotation);
                var processor = new PdfCanvasProcessor(collector);
                processor.ProcessPageContent(page);
                result[pageNum] = collector.Characters;
            }

            return result;
        }

        private static List<List<VisualChar>> ExtractVisualLinesInNormalizedRect(List<VisualChar> chars, PdfMarkedRegion region) {
            var lines = new List<List<VisualChar>>();
            if (chars.Count == 0) return lines;

            float left = region.NormalizedX;
            float right = region.NormalizedX + region.NormalizedWidth;
            float top = region.NormalizedY;
            float bottom = region.NormalizedY + region.NormalizedHeight;

            var matched = chars
                .Where(c => c.VisualX >= left && c.VisualX <= right &&
                            c.VisualY >= top && c.VisualY <= bottom)
                .ToList();

            if (matched.Count == 0) return lines;

            matched.Sort((a, b) => a.VisualY.CompareTo(b.VisualY));

            foreach (var ch in matched) {
                if (lines.Count == 0) {
                    lines.Add(new List<VisualChar> { ch });
                    continue;
                }

                var currentLine = lines[^1];
                float lineAvgY = currentLine.Average(c => c.VisualY);
                float lineTol = Math.Max(0.006f, currentLine.Average(c => c.NormalizedHeight) * 0.65f);

                if (Math.Abs(ch.VisualY - lineAvgY) <= lineTol) {
                    currentLine.Add(ch);
                } else {
                    lines.Add(new List<VisualChar> { ch });
                }
            }

            return lines;
        }

        private static string JoinVisualLineChars(List<VisualChar> line) {
            if (line.Count == 0) return string.Empty;

            line.Sort((a, b) => a.VisualX.CompareTo(b.VisualX));
            var sb = new StringBuilder();
            VisualChar? prev = null;
            foreach (var ch in line) {
                if (prev != null && ch.Text != " " && prev.Text != " ") {
                    float gap = ch.VisualLeft - prev.VisualRight;
                    float spaceThreshold = Math.Max(prev.NormalizedSpaceWidth * 0.4f, 0.0035f);
                    if (gap > spaceThreshold) {
                        sb.Append(' ');
                    }
                }
                sb.Append(ch.Text);
                prev = ch;
            }

            return sb.ToString().Trim();
        }

        private static List<string> SplitLineIntoColumnCells(List<VisualChar> line) {
            var cells = new List<string>();
            if (line.Count == 0) return cells;

            line.Sort((a, b) => a.VisualX.CompareTo(b.VisualX));
            var currentCell = new List<VisualChar>();
            VisualChar? prev = null;

            foreach (var ch in line) {
                if (prev != null && ch.Text != " " && prev.Text != " ") {
                    float gap = ch.VisualLeft - prev.VisualRight;
                    float columnGapThreshold = Math.Max(prev.NormalizedSpaceWidth * 3.0f, 0.025f);
                    if (gap > columnGapThreshold && currentCell.Count > 0) {
                        cells.Add(JoinVisualLineChars(currentCell));
                        currentCell.Clear();
                    }
                }
                currentCell.Add(ch);
                prev = ch;
            }

            if (currentCell.Count > 0) {
                cells.Add(JoinVisualLineChars(currentCell));
            }

            return cells;
        }

        private static bool HasMultipleColumns(List<List<VisualChar>> lines) {
            int multiColumnLines = 0;
            foreach (var line in lines) {
                if (SplitLineIntoColumnCells(line).Count >= 2) {
                    multiColumnLines++;
                    if (multiColumnLines >= 2 || lines.Count == 1) {
                        return true;
                    }
                }
            }
            return false;
        }

        private static XElement BuildTableXElement(List<List<VisualChar>> lines) {
            var tableElem = new XElement("Table");
            for (int rowIdx = 0; rowIdx < lines.Count; rowIdx++) {
                var rowElem = new XElement("Row", new XAttribute("Index", rowIdx + 1));
                foreach (string cellText in SplitLineIntoColumnCells(lines[rowIdx])) {
                    rowElem.Add(new XElement("td", cellText));
                }
                tableElem.Add(rowElem);
            }
            return tableElem;
        }

        private static string JoinVisualLines(List<List<VisualChar>> lines) {
            if (lines.Count == 0) return string.Empty;

            var sb = new StringBuilder();
            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++) {
                if (lineIdx > 0) {
                    sb.AppendLine();
                }
                sb.Append(JoinVisualLineChars(lines[lineIdx]));
            }

            return sb.ToString().Trim();
        }

        private static string ExtractTextInsideNormalizedRect(List<VisualChar> chars, PdfMarkedRegion region) {
            var lines = ExtractVisualLinesInNormalizedRect(chars, region);
            return JoinVisualLines(lines);
        }

        private sealed class VisualChar {
            public string Text { get; init; } = string.Empty;
            public float VisualX { get; init; }
            public float VisualY { get; init; }
            public float VisualLeft { get; init; }
            public float VisualRight { get; init; }
            public float NormalizedHeight { get; init; }
            public float NormalizedSpaceWidth { get; init; }
        }

        private sealed class VisualCharacterCollector : ITextExtractionStrategy {
            private readonly iText.Kernel.Geom.Rectangle _cropBox;
            private readonly int _rotation;

            public List<VisualChar> Characters { get; } = new();

            public VisualCharacterCollector(iText.Kernel.Geom.Rectangle cropBox, int rotation) {
                _cropBox = cropBox;
                _rotation = rotation;
            }

            public ICollection<EventType> GetSupportedEvents() {
                return new[] { EventType.RENDER_TEXT };
            }

            public void EventOccurred(IEventData data, EventType type) {
                if (type != EventType.RENDER_TEXT || data is not TextRenderInfo renderInfo) return;

                var charInfos = renderInfo.GetCharacterRenderInfos();
                if (charInfos != null && charInfos.Count > 0) {
                    foreach (var charInfo in charInfos) {
                        AddRenderInfo(charInfo);
                    }
                } else {
                    AddRenderInfo(renderInfo);
                }
            }

            private void AddRenderInfo(TextRenderInfo info) {
                string text = info.GetText();
                if (string.IsNullOrEmpty(text)) return;

                var descent = info.GetDescentLine().GetBoundingRectangle();
                var ascent = info.GetAscentLine().GetBoundingRectangle();

                float minX = Math.Min(descent.GetLeft(), ascent.GetLeft());
                float maxX = Math.Max(descent.GetRight(), ascent.GetRight());
                float minY = Math.Min(descent.GetBottom(), ascent.GetBottom());
                float maxY = Math.Max(descent.GetTop(), ascent.GetTop());

                float cropW = Math.Max(1f, _cropBox.GetWidth());
                float cropH = Math.Max(1f, _cropBox.GetHeight());

                (float vx1, float vy1) = MapToVisual((minX - _cropBox.GetLeft()) / cropW, (minY - _cropBox.GetBottom()) / cropH);
                (float vx2, float vy2) = MapToVisual((maxX - _cropBox.GetLeft()) / cropW, (maxY - _cropBox.GetBottom()) / cropH);

                float vLeft = Math.Min(vx1, vx2);
                float vRight = Math.Max(vx1, vx2);
                float vTop = Math.Min(vy1, vy2);
                float vBottom = Math.Max(vy1, vy2);

                float spaceAxisSpan = (_rotation == 90 || _rotation == 270) ? cropH : cropW;
                float normSpaceW = Math.Abs(info.GetSingleSpaceWidth()) / spaceAxisSpan;

                Characters.Add(new VisualChar {
                    Text = text,
                    VisualX = (vLeft + vRight) * 0.5f,
                    VisualY = (vTop + vBottom) * 0.5f,
                    VisualLeft = vLeft,
                    VisualRight = vRight,
                    NormalizedHeight = vBottom - vTop,
                    NormalizedSpaceWidth = normSpaceW
                });
            }

            private (float vx, float vy) MapToVisual(float u, float v) {
                return _rotation switch {
                    90 => (v, u),
                    180 => (1f - u, v),
                    270 => (1f - v, 1f - u),
                    _ => (u, 1f - v)
                };
            }

            public string GetResultantText() => string.Concat(Characters.Select(c => c.Text));
        }
    }
}