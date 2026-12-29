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

    [Fact]
    public void MiddleCanvas_ScrollClampsToFunctoidContentHeight() {
        var control = new SkiaMapperControl { Width = 900, Height = 500 };
        control.ActiveFunctoids.Add(new FunctoidInstance {
            X = 50,
            Y = 900,
            Width = 110,
            Height = 36,
            Definition = new FunctoidDefinition { Id = 1, Name = "Test" }
        });

        float expectedContentHeight = 900f + 36f + 120f;
        Assert.Equal(expectedContentHeight, control.GetCanvasContentHeight());

        control.CanvasScrollY = -2000f;
        Assert.Equal(-(expectedContentHeight - 500f), control.CanvasScrollY);

        control.CanvasScrollY = 100f;
        Assert.Equal(0f, control.CanvasScrollY);
    }

    [Fact]
    public void CanvasGroup_MarksFunctoidsInArea_MovesTogether_AndPersistsAcrossSaveLoad() {
        var control = new SkiaMapperControl { Width = 1000, Height = 700 };
        var f1 = new FunctoidInstance { Id = Guid.NewGuid(), X = 40, Y = 40, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 1, Name = "Trim" } };
        var f2 = new FunctoidInstance { Id = Guid.NewGuid(), X = 80, Y = 100, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 2, Name = "Add" } };
        var outside = new FunctoidInstance { Id = Guid.NewGuid(), X = 320, Y = 300, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 3, Name = "Outside" } };

        control.ActiveFunctoids.Add(f1);
        control.ActiveFunctoids.Add(f2);
        control.ActiveFunctoids.Add(outside);

        var group = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(20, 20, 210, 160));

        Assert.NotNull(group);
        group!.ColorHex = "#8E44AD";
        Assert.Equal(2, group!.FunctoidIds.Count);
        Assert.Contains(f1.Id, group.FunctoidIds);
        Assert.Contains(f2.Id, group.FunctoidIds);
        Assert.DoesNotContain(outside.Id, group.FunctoidIds);

        float origGroupX = group.X;
        float origGroupY = group.Y;
        control.MoveCanvasGroup(group, 50f, 30f);

        Assert.Equal(origGroupX + 50f, group.X);
        Assert.Equal(origGroupY + 30f, group.Y);
        Assert.Equal(90f, f1.X);
        Assert.Equal(70f, f1.Y);
        Assert.Equal(130f, f2.X);
        Assert.Equal(130f, f2.Y);
        Assert.Equal(320f, outside.X);
        Assert.Equal(300f, outside.Y);

        var state = control.BuildProjectState();
        var serializer = new System.Xml.Serialization.XmlSerializer(typeof(MappingProjectState));
        using var sw = new StringWriter();
        serializer.Serialize(sw, state);

        var reloadedControl = new SkiaMapperControl { Width = 1000, Height = 700 };
        Assert.True(reloadedControl.LoadConfiguration(sw.ToString()));
        var reloadedGroup = Assert.Single(reloadedControl.CanvasGroups);
        Assert.Equal(group.Name, reloadedGroup.Name);
        Assert.Equal("#8E44AD", reloadedGroup.ColorHex);
        Assert.Equal(2, reloadedGroup.FunctoidIds.Count);
    }

    [Fact]
    public void SyncFunctoidGroupMembership_AddsWhenDraggedIntoGroup_AndRemovesWhenDraggedOut() {
        var control = new SkiaMapperControl { Width = 1000, Height = 700 };
        var f1 = new FunctoidInstance { Id = Guid.NewGuid(), X = 40, Y = 40, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 1, Name = "Trim" } };
        var f2 = new FunctoidInstance { Id = Guid.NewGuid(), X = 350, Y = 300, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 2, Name = "Add" } };

        control.ActiveFunctoids.Add(f1);
        control.ActiveFunctoids.Add(f2);

        var group = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(20, 20, 240, 180));
        Assert.NotNull(group);
        Assert.Single(group!.FunctoidIds);

        // Drag f2 inside the group bounds
        f2.X = 80;
        f2.Y = 100;
        control.SyncFunctoidGroupMembership(f2);
        Assert.Equal(2, group.FunctoidIds.Count);
        Assert.Contains(f2.Id, group.FunctoidIds);

        // Drag f2 back outside the group bounds
        f2.X = 400;
        f2.Y = 350;
        control.SyncFunctoidGroupMembership(f2);
        Assert.Single(group.FunctoidIds);
        Assert.DoesNotContain(f2.Id, group.FunctoidIds);
    }

    [Fact]
    public void ResizeCanvasGroup_UpdatesBoundsAndSyncsFunctoidMembership() {
        var control = new SkiaMapperControl { Width = 1000, Height = 700 };
        var f1 = new FunctoidInstance { Id = Guid.NewGuid(), X = 40, Y = 40, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 1, Name = "Trim" } };
        var f2 = new FunctoidInstance { Id = Guid.NewGuid(), X = 260, Y = 100, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 2, Name = "Add" } };

        control.ActiveFunctoids.Add(f1);
        control.ActiveFunctoids.Add(f2);

        var group = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(20, 20, 180, 120));
        Assert.NotNull(group);
        Assert.Single(group!.FunctoidIds);

        // Expand group to cover f2
        control.ResizeCanvasGroup(group, group.X, group.Y, 380f, 160f);
        Assert.Equal(380f, group.Width);
        Assert.Equal(160f, group.Height);
        Assert.Equal(2, group.FunctoidIds.Count);
        Assert.Contains(f2.Id, group.FunctoidIds);

        // Shrink group back so f2 is excluded
        control.ResizeCanvasGroup(group, group.X, group.Y, 170f, 100f);
        Assert.Single(group.FunctoidIds);
        Assert.DoesNotContain(f2.Id, group.FunctoidIds);
    }

    [Fact]
    public void FindConnectionAtPosition_FindsWireInsideCanvasGroup() {
        var control = new SkiaMapperControl { Width = 1000, Height = 700 };
        var f1 = new FunctoidInstance { Id = Guid.NewGuid(), X = 40, Y = 80, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 1, Name = "Trim" } };
        var f2 = new FunctoidInstance { Id = Guid.NewGuid(), X = 260, Y = 80, Width = 110, Height = 36, Definition = new FunctoidDefinition { Id = 2, Name = "Add" } };
        control.ActiveFunctoids.Add(f1);
        control.ActiveFunctoids.Add(f2);

        var wire = new MappingConnection {
            Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = f1.Id },
            Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = f2.Id, InputIndex = 0 }
        };
        control.Connections.Add(wire);

        var group = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(20, 40, 400, 160));
        Assert.NotNull(group);

        // Midpoint of wire between f1 right edge (leftTreeWidth + 150, 98) and f2 left edge (leftTreeWidth + 260, 98)
        float midX = control.BuildProjectState().LeftTreeWidth + 205f;
        float midY = 98f;
        var found = control.FindConnectionAtPosition(midX, midY);
        Assert.Same(wire, found);
    }

    [Fact]
    public void NestedGroupBoxes_MoveTogether_AndAssignFunctoidToInnermostGroup() {
        var control = new SkiaMapperControl { Width = 1400, Height = 700 };
        var innerFunctoid = new FunctoidInstance { Id = Guid.NewGuid(), X = 80, Y = 80, Width = 110, Height = 36 };
        var outerFunctoid = new FunctoidInstance { Id = Guid.NewGuid(), X = 240, Y = 80, Width = 110, Height = 36 };
        control.ActiveFunctoids.Add(innerFunctoid);
        control.ActiveFunctoids.Add(outerFunctoid);

        var outerGroup = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(20, 20, 420, 260));
        var innerGroup = control.CreateCanvasGroupFromRect(new SkiaSharp.SKRect(60, 50, 210, 150));
        Assert.NotNull(outerGroup);
        Assert.NotNull(innerGroup);

        control.SyncFunctoidGroupMembership(innerFunctoid);
        Assert.Contains(innerFunctoid.Id, innerGroup!.FunctoidIds);
        Assert.DoesNotContain(innerFunctoid.Id, outerGroup!.FunctoidIds);

        float origInnerX = innerGroup.X;
        float origInnerY = innerGroup.Y;
        float origInnerFx = innerFunctoid.X;
        float origOuterFx = outerFunctoid.X;

        control.MoveCanvasGroup(outerGroup, 40f, 25f);

        Assert.Equal(origInnerX + 40f, innerGroup.X);
        Assert.Equal(origInnerY + 25f, innerGroup.Y);
        Assert.Equal(origInnerFx + 40f, innerFunctoid.X);
        Assert.Equal(origOuterFx + 40f, outerFunctoid.X);

        // Moving innerGroup stays clamped inside outerGroup bounds
        control.MoveCanvasGroup(innerGroup, 1000f, 1000f);
        Assert.Equal(outerGroup.X + outerGroup.Width - innerGroup.Width - 4f, innerGroup.X);
        Assert.Equal(outerGroup.Y + outerGroup.Height - innerGroup.Height - 4f, innerGroup.Y);
    }
}

