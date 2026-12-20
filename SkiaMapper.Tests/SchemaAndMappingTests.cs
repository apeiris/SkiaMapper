using System;
using System.IO;
using System.Linq;
using System.Text;
using SkiaMapper.Controls;
using SkiaMapper.Forms;
using SkiaMapper.Models;
using Xunit;

namespace SkiaMapper.Tests;

public class SchemaAndMappingTests {
    private static SchemaNode BuildSampleTree() {
        return new SchemaNode {
            Name = "Interchange",
            IsExpanded = true,
            Children = {
                new SchemaNode {
                    Name = "ISA",
                    IsExpanded = true,
                    Children = {
                        new SchemaNode { Name = "ISA01" },
                        new SchemaNode {
                            Name = "FunctionGroup",
                            IsExpanded = true,
                            Children = {
                                new SchemaNode { Name = "GS" }
                            }
                        }
                    }
                }
            }
        };
    }

    [Fact]
    public void ToggleTreeCollapse_CollapsesAndExpandsDescendants_WhileKeepingRootExpanded() {
        var root = BuildSampleTree();

        Assert.False(SkiaMapperControl.IsTreeCollapsed(root));

        SkiaMapperControl.ToggleTreeCollapse(root);
        Assert.True(root.IsExpanded);
        Assert.True(SkiaMapperControl.IsTreeCollapsed(root));
        Assert.False(root.Children[0].IsExpanded);
        Assert.False(root.Children[0].Children[1].IsExpanded);

        SkiaMapperControl.ToggleTreeCollapse(root);
        Assert.False(SkiaMapperControl.IsTreeCollapsed(root));
        Assert.True(root.Children[0].IsExpanded);
        Assert.True(root.Children[0].Children[1].IsExpanded);
    }

    [Fact]
    public void FindMatchingTreePaths_MatchesNamesAndConstantValues() {
        var root = BuildSampleTree();

        var matches = SchemaFindDialog.FindMatchingTreePaths(
            root,
            "SPACES_CONST",
            path => path == "Interchange/ISA/ISA01" ? "SPACES_CONST" : null);

        Assert.Single(matches);
        Assert.Equal("Interchange/ISA/ISA01", matches[0]);
    }

    [Fact]
    public void LoadSchemaFromFile_HandlesUtf8WithoutBom() {
        string tempXml = Path.Combine(Path.GetTempPath(), $"SkiaMapper_NoBom_{Guid.NewGuid():N}.xml");
        try {
            File.WriteAllText(tempXml, "<Claim><Patient><Name>DOE</Name></Patient></Claim>", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            SchemaNode? root = MainForm.LoadSchemaFromFile(tempXml);

            Assert.NotNull(root);
            Assert.Equal("Claim", root!.Name);
            Assert.Equal("Patient", root.Children[0].Name);
            Assert.Equal("Name", root.Children[0].Children[0].Name);
        } finally {
            if (File.Exists(tempXml)) File.Delete(tempXml);
        }
    }

    [Fact]
    public void DestinationConstants_PruneConstantsNotIn_PreservesValidPathsOnly() {
        var destControl = new DestinationSchemaControl();
        destControl.SetConstants(new[] {
            new DestinationConstant { NodePath = "Interchange/ISA/ISA01", Value = "00" },
            new DestinationConstant { NodePath = "Interchange/ISA/RemovedNode", Value = "99" }
        });

        destControl.PruneConstantsNotIn(new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal) {
            "Interchange",
            "Interchange/ISA",
            "Interchange/ISA/ISA01"
        });

        var remaining = destControl.GetAllConstants();
        var kept = Assert.Single(remaining);
        Assert.Equal("Interchange/ISA/ISA01", kept.NodePath);
        Assert.Equal("00", kept.Value);
    }

    [Fact]
    public void PdfMarkedRegion_ToNodePath_ProducesExpectedPrefix() {
        var region = new PdfMarkedRegion {
            Id = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            Name = "Box53",
            IsLoop = false
        };

        Assert.Equal($"{PdfMarkedRegion.NodePathPrefix}11111111-2222-3333-4444-555555555555", region.ToNodePath());
    }

    [Fact]
    public void ReloadEditedDestinationSchema_ShowsAddedElementsAndPreservesExistingMappings() {
        string tempXml = Path.Combine(Path.GetTempPath(), $"SkiaMapper_EditDest_{Guid.NewGuid():N}.xml");
        string tempXsd = Path.ChangeExtension(tempXml, ".xsd");
        try {
            File.WriteAllText(tempXml, "<Interchange><ISA><ISA01>00</ISA01></ISA></Interchange>", new UTF8Encoding(false));

            var mapper = new SkiaMapperControl();
            mapper.DestinationPanelControl.DestinationPath = tempXml;
            mapper.DestinationRoot = MainForm.LoadSchemaFromFile(tempXml);
            mapper.Connections.Add(new MappingConnection {
                Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/AuthQual" },
                Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Interchange/ISA/ISA01" }
            });

            // Edit destination XML to add ISA02
            File.WriteAllText(tempXml, "<Interchange><ISA><ISA01>00</ISA01><ISA02>          </ISA02></ISA></Interchange>", new UTF8Encoding(false));

            bool reloaded = mapper.DestinationPanelControl.ReloadEditedDestinationSchema(tempXml);

            Assert.True(reloaded);
            var isaNode = mapper.DestinationRoot!.Children.First(c => c.Name == "ISA");
            Assert.Contains(isaNode.Children, c => c.Name == "ISA02");
            var keptConn = Assert.Single(mapper.Connections);
            Assert.Equal("Interchange/ISA/ISA01", keptConn.Target.NodePath);
        } finally {
            if (File.Exists(tempXml)) File.Delete(tempXml);
            if (File.Exists(tempXsd)) File.Delete(tempXsd);
        }
    }

    [Fact]
    public void BuildSchemaTreeFromXmlStatic_ShowsRepeatedSiblingSegmentsAsIndexedNodes() {
        var doc = new System.Xml.XmlDocument();
        doc.LoadXml("""
            <Loop LoopId="2300">
              <CLM><CLM01>756048Q</CLM01></CLM>
              <DTP><DTP01>434</DTP01><DTP03>19960911</DTP03></DTP>
              <DTP><DTP01>435</DTP01><DTP03>199609111402</DTP03></DTP>
              <DTP><DTP01>096</DTP01><DTP03>1134</DTP03></DTP>
            </Loop>
            """);

        var root = MainForm.BuildSchemaTreeFromXmlStatic(doc.DocumentElement!, 0);

        Assert.Equal("Loop [2300]", root.Name);
        Assert.Contains(root.Children, c => c.Name == "CLM");
        Assert.Contains(root.Children, c => c.Name == "DTP[1]");
        Assert.Contains(root.Children, c => c.Name == "DTP[2]");
        Assert.Contains(root.Children, c => c.Name == "DTP[3]");
    }

    [Fact]
    public void OutputViewerForm_SetsTitleWithElementCount() {
        string xml = "<Interchange><ISA><ISA01>00</ISA01><ISA02>          </ISA02></ISA></Interchange>";

        Assert.Equal(4, OutputViewerForm.CountXmlElements(xml));
        Assert.Equal(0, OutputViewerForm.CountXmlElements("not xml"));

        Exception? captured = null;
        var thread = new System.Threading.Thread(() => {
            string tempXml = Path.Combine(Path.GetTempPath(), $"SkiaMapper_Viewer_{Guid.NewGuid():N}.xml");
            try {
                File.WriteAllText(tempXml, xml, new UTF8Encoding(false));
                using var viewer = new OutputViewerForm(tempXml, "Transformed output");
                Assert.Equal("Transformed output (4 elements)", viewer.Text);
                Assert.Equal(4, viewer.ElementCount);
            } catch (Exception ex) {
                captured = ex;
            } finally {
                if (File.Exists(tempXml)) File.Delete(tempXml);
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured != null) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}

