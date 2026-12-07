using System;

namespace SkiaMapper.Models {
    /// <summary>
    /// Represents a user-marked rectangular area on a PDF page treated as a mappable input field.
    /// Coordinates are stored normalized [0..1] in top-left image space of the page so regions
    /// stay aligned across panel resizes.
    /// </summary>
    public class PdfMarkedRegion {
        public const string NodePathPrefix = "PdfRegion/";

        public Guid Id { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = "Field_1";
        public int PageNumber { get; set; } = 1;

        public float NormalizedX { get; set; }
        public float NormalizedY { get; set; }
        public float NormalizedWidth { get; set; }
        public float NormalizedHeight { get; set; }

        public string ExtractedText { get; set; } = string.Empty;

        /// <summary>
        /// Controls whether the label pill is aligned to the right edge of the marked rectangle instead of the left.
        /// </summary>
        public bool LabelOnRight { get; set; } = false;

        /// <summary>
        /// When true, this region acts as a repeating row container (loop) for child fields marked inside it.
        /// </summary>
        public bool IsLoop { get; set; } = false;

        /// <summary>
        /// Optional parent loop region ID when this field is marked inside a repeating loop region.
        /// </summary>
        public Guid? ParentRegionId { get; set; }

        /// <summary>
        /// When true, collects text below NormalizedY within [NormalizedX..NormalizedX+NormalizedWidth]
        /// until a vertical gap larger than GapThreshold is encountered.
        /// </summary>
        public bool StopOnLargeGap { get; set; } = false;

        /// <summary>
        /// Normalized vertical gap threshold [0..1] for StopOnLargeGap mode (default 0.03 ≈ 24pt on Letter page).
        /// </summary>
        public float GapThreshold { get; set; } = 0.03f;

        /// <summary>
        /// When true, extracted text is structured as an XML Table/Row/td hierarchy.
        /// </summary>
        public bool IsTable { get; set; } = false;

        public string ToNodePath() => $"{NodePathPrefix}{Id}";

        public static bool TryParseRegionId(string? nodePath, out Guid regionId) {
            regionId = Guid.Empty;
            if (string.IsNullOrWhiteSpace(nodePath) ||
                !nodePath.StartsWith(NodePathPrefix, StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
            return Guid.TryParse(nodePath.Substring(NodePathPrefix.Length).Trim(), out regionId);
        }
    }
}

