using iText.Forms;
using iText.Forms.Fields;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using SkiaMapper.Models;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfiumViewer;
using iTextPdfDocument = iText.Kernel.Pdf.PdfDocument;
using PdfiumPdfDocument = PdfiumViewer.PdfDocument;

namespace SkiaMapper.Adapters {
    public class PdfDocumentSourceAdapter : ISourceDocumentPlugin {
        private const double RowTolerance = 12.0;
        private const int MinTableRowColumns = 3;

        public string FormatName => "PDF Document Adapter";
        public string FileFilter => "PDF Documents (*.pdf)|*.pdf|All Files (*.*)|*.*";

        public bool CanHandle(string filePath) {
            if (string.IsNullOrWhiteSpace(filePath)) return false;
            return Path.GetExtension(filePath).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
        }

        public SchemaNode ParseSchema(string filePath) {
            var rootNode = new SchemaNode {
                Name = Path.GetFileName(filePath),
                IsExpanded = true,
                Children = new List<SchemaNode>()
            };

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) {
                rootNode.Children.Add(new SchemaNode {
                    Name = "[PDF File Not Found]",
                    IsExpanded = false
                });
                return rootNode;
            }

            using var pdfReader = new PdfReader(filePath);
            using var pdfDoc = new iTextPdfDocument(pdfReader);

            AddDocumentInfoNode(pdfDoc, rootNode);
            AddAcroFormNode(pdfDoc, rootNode);
            AddPagesContentNode(pdfDoc, rootNode);

            if (rootNode.Children.Count == 0) {
                rootNode.Children.Add(new SchemaNode {
                    Name = "[No Content Found in PDF]",
                    IsExpanded = false
                });
            }

            return rootNode;
        }

        private static void AddDocumentInfoNode(iTextPdfDocument pdfDoc, SchemaNode rootNode) {
            var info = pdfDoc.GetDocumentInfo();
            var infoNode = new SchemaNode {
                Name = "Document Info",
                IsExpanded = false,
                Children = new List<SchemaNode> {
                    new() { Name = $"Pages: {pdfDoc.GetNumberOfPages()}" },
                    new() { Name = $"Title: {info.GetTitle() ?? string.Empty}" },
                    new() { Name = $"Author: {info.GetAuthor() ?? string.Empty}" },
                    new() { Name = $"Subject: {info.GetSubject() ?? string.Empty}" }
                }
            };
            rootNode.Children.Add(infoNode);
        }

        private static void AddAcroFormNode(iTextPdfDocument pdfDoc, SchemaNode rootNode) {
            PdfAcroForm acroForm = PdfAcroForm.GetAcroForm(pdfDoc, false);
            if (acroForm == null) return;

            IDictionary<string, PdfFormField> fields = acroForm.GetAllFormFields();
            if (fields == null || fields.Count == 0) return;

            var formNode = new SchemaNode {
                Name = "AcroForm Fields",
                IsExpanded = true,
                Children = new List<SchemaNode>()
            };

            foreach (var kvp in fields) {
                string val = kvp.Value.GetValueAsString() ?? string.Empty;
                formNode.Children.Add(new SchemaNode {
                    Name = string.IsNullOrEmpty(val) ? kvp.Key : $"{kvp.Key}: {val}",
                    IsExpanded = false
                });
            }

            rootNode.Children.Add(formNode);
        }

        private static void AddPagesContentNode(iTextPdfDocument pdfDoc, SchemaNode rootNode) {
            int totalPages = pdfDoc.GetNumberOfPages();
            var contentNode = new SchemaNode {
                Name = "Document Content",
                IsExpanded = true,
                Children = new List<SchemaNode>()
            };

            for (int pageNum = 1; pageNum <= totalPages; pageNum++) {
                var page = pdfDoc.GetPage(pageNum);
                var pageSize = page.GetPageSize();
                var listener = new PdfSourcePlugin.CustomTextListener();
                var processor = new PdfCanvasProcessor(listener);
                processor.ProcessPageContent(page);

                var pageNode = new SchemaNode {
                    Name = $"Page {pageNum}",
                    IsExpanded = true,
                    Children = new List<SchemaNode> {
                        new() { Name = $"@Width: {pageSize.GetWidth():0.##}" },
                        new() { Name = $"@Height: {pageSize.GetHeight():0.##}" }
                    }
                };

                var rowGroups = listener.Chunks
                    .Where(c => !string.IsNullOrWhiteSpace(c.Text))
                    .GroupBy(c => Math.Round(c.Y / RowTolerance) * RowTolerance)
                    .OrderByDescending(g => g.Key);

                int seq = 1;
                foreach (var group in rowGroups) {
                    if (group.Count() >= MinTableRowColumns) {
                        var loopNode = new SchemaNode {
                            Name = $"Loop [PO1] (Seq: {seq++})",
                            IsExpanded = false,
                            Children = new List<SchemaNode>()
                        };

                        foreach (var chunk in group.OrderBy(c => c.X)) {
                            loopNode.Children.Add(CreateBlockNode(chunk));
                        }

                        pageNode.Children.Add(loopNode);
                    } else {
                        foreach (var chunk in group.OrderBy(c => c.X)) {
                            pageNode.Children.Add(CreateBlockNode(chunk));
                        }
                    }
                }

                contentNode.Children.Add(pageNode);
            }

            if (contentNode.Children.Count > 0) {
                rootNode.Children.Add(contentNode);
            }
        }

        private static SchemaNode CreateBlockNode(PdfSourcePlugin.PdfTextBlock chunk) {
            return new SchemaNode {
                Name = "Block",
                IsExpanded = false,
                Children = new List<SchemaNode> {
                    new() { Name = $"@Text: {chunk.Text.Trim()}" },
                    new() { Name = $"@X: {chunk.X}" },
                    new() { Name = $"@Y: {chunk.Y}" }
                }
            };
        }

        public static SKBitmap? RenderPdfPageToSKBitmap(string pdfPath, int pageIndex = 0, int dpi = 120) {
            if (string.IsNullOrWhiteSpace(pdfPath) || !File.Exists(pdfPath)) return null;

            //using var doc = PdfDocument.Load(pdfPath);
            using var doc = PdfiumViewer.PdfDocument.Load(pdfPath);
            if (pageIndex < 0 || pageIndex >= doc.PageCount) return null;

            var size = doc.PageSizes[pageIndex];
            float scale = dpi / 72f;
            int width = Math.Max(1, (int)(size.Width * scale));
            int height = Math.Max(1, (int)(size.Height * scale));

            using var image = doc.Render(pageIndex, width, height, dpi, dpi, PdfRenderFlags.Annotations);
            using var ms = new MemoryStream();
            image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            ms.Position = 0;

            return SKBitmap.Decode(ms);
        }
    }
}
