using System.Collections.Generic;
using System.Xml.Serialization;

namespace SkiaMapper.Models {
    [XmlRoot("MappingProject")]
    public class MappingProjectState {
        [XmlAttribute("Version")]
        public string Version { get; set; } = "1.0";

        [XmlElement("SourceSchemaPath")]
        public string SourceSchemaPath { get; set; } = string.Empty;

        [XmlElement("DestinationSchemaPath")]
        public string DestinationSchemaPath { get; set; } = string.Empty;

        [XmlElement("XsltPath")]
        public string XsltPath { get; set; } = string.Empty;

        [XmlArray("ActiveFunctoids")]
        [XmlArrayItem("FunctoidInstance")]
        public List<FunctoidInstance> ActiveFunctoids { get; set; } = new();

        [XmlArray("Connections")]
        [XmlArrayItem("MappingConnection")]
        public List<MappingConnection> Connections { get; set; } = new();

        [XmlArray("PdfMarkedRegions")]
        [XmlArrayItem("PdfMarkedRegion")]
        public List<PdfMarkedRegion> PdfMarkedRegions { get; set; } = new();

        [XmlArray("DestinationConstants")]
        [XmlArrayItem("DestinationConstant")]
        public List<DestinationConstant> DestinationConstants { get; set; } = new();

        [XmlElement("LeftTreeWidth")]
        public float LeftTreeWidth { get; set; }

        [XmlElement("RightTreeWidth")]
        public float RightTreeWidth { get; set; }

        [XmlElement("PaletteLeft")]
        public float PaletteLeft { get; set; } = -1f;

        [XmlElement("PaletteTop")]
        public float PaletteTop { get; set; } = -1f;

        [XmlElement("IsPaletteExpanded")]
        public bool IsPaletteExpanded { get; set; } = true;

        [XmlElement("PdfPageIndex")]
        public int PdfPageIndex { get; set; } = 0;

        [XmlElement("PdfZoom")]
        public float PdfZoom { get; set; } = 1.0f;

        [XmlElement("PdfPanX")]
        public float PdfPanX { get; set; } = 0f;

        [XmlElement("PdfPanY")]
        public float PdfPanY { get; set; } = 0f;

        [XmlElement("WindowLeft")]
        public int WindowLeft { get; set; }

        [XmlElement("WindowTop")]
        public int WindowTop { get; set; }

        [XmlElement("WindowWidth")]
        public int WindowWidth { get; set; }

        [XmlElement("WindowHeight")]
        public int WindowHeight { get; set; }

        [XmlElement("WindowState")]
        public int WindowState { get; set; }

        [XmlElement("BottomLogHeight")]
        public int BottomLogHeight { get; set; }

        [XmlElement("ActiveTabIndex")]
        public int ActiveTabIndex { get; set; }

        [XmlElement("ShowOutputChecked")]
        public bool ShowOutputChecked { get; set; } = true;

        [XmlElement("SourceScrollY")]
        public float SourceScrollY { get; set; }

        [XmlElement("DestinationScrollY")]
        public float DestinationScrollY { get; set; }
    }

    public class DestinationConstant {
        [XmlAttribute("NodePath")]
        public string NodePath { get; set; } = string.Empty;

        [XmlIgnore]
        public string Value { get; set; } = string.Empty;

        [XmlAttribute("Value")]
        public string SerializedValue {
            get => Value;
            set => Value = value ?? string.Empty;
        }

        [XmlElement("Value")]
        public string? LegacyElementValue {
            get => null;
            set {
                if (!string.IsNullOrEmpty(value)) {
                    Value = value;
                }
            }
        }
    }
}