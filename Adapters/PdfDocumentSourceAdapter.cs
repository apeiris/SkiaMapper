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
            if (region == null || string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                return string.Empty;
            }

            var results = ExtractTextFromRegions(filePath, new[] { region });
            return results.TryGetValue(region.Id, out string? text) ? text : string.Empty;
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
            var extractedValues = ExtractTextFromRegions(filePath, regionList);

            var rootElement = new XElement("PdfDocument");
            var markedFieldsElement = new XElement("MarkedFields");

            foreach (var region in regionList) {
                string value = extractedValues.TryGetValue(region.Id, out string? liveText)
                    ? liveText
                    : (region.ExtractedText ?? string.Empty);

                markedFieldsElement.Add(new XElement("Field",
                    new XAttribute("Id", region.Id.ToString()),
                    new XAttribute("Name", region.Name ?? string.Empty),
                    new XAttribute("Page", region.PageNumber),
                    value));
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

        private static string ExtractTextInsideNormalizedRect(List<VisualChar> chars, PdfMarkedRegion region) {
            if (chars.Count == 0) return string.Empty;

            float left = region.NormalizedX;
            float right = region.NormalizedX + region.NormalizedWidth;
            float top = region.NormalizedY;
            float bottom = region.NormalizedY + region.NormalizedHeight;

            var matched = chars
                .Where(c => c.VisualX >= left && c.VisualX <= right &&
                            c.VisualY >= top && c.VisualY <= bottom)
                .ToList();

            if (matched.Count == 0) return string.Empty;

            // Sort top-to-bottom first so we can cluster characters into visual lines
            matched.Sort((a, b) => a.VisualY.CompareTo(b.VisualY));

            var lines = new List<List<VisualChar>>();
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

            var sb = new StringBuilder();
            for (int lineIdx = 0; lineIdx < lines.Count; lineIdx++) {
                var line = lines[lineIdx];
                line.Sort((a, b) => a.VisualX.CompareTo(b.VisualX));

                if (lineIdx > 0) {
                    sb.AppendLine();
                }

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
            }

            return sb.ToString().Trim();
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