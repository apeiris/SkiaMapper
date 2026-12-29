using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Xsl;
using SkiaMapper.Models;
using SkiaMapper.Services;
using Xunit;

namespace SkiaMapper.Tests;

public class XsltMapGeneratorTests {
    private static void RunOnStaThread(Action action) {
        Exception? captured = null;
        var thread = new Thread(() => {
            try {
                action();
            } catch (Exception ex) {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured != null) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
    private static string ExecuteXslt(string xsltPayload, string sourceXml, object extensionObj) {
        var xslt = new XslCompiledTransform();
        using var xsltReader = XmlReader.Create(new StringReader(xsltPayload));
        xslt.Load(xsltReader);

        var args = new XsltArgumentList();
        args.AddExtensionObject("urn:my-scripts", extensionObj);

        using var srcReader = XmlReader.Create(new StringReader(sourceXml));
        using var sw = new StringWriter();
        using var writer = XmlWriter.Create(sw, xslt.OutputSettings);
        xslt.Transform(srcReader, args, writer);
        return sw.ToString();
    }

    [Fact]
    public void CompileAndExecute_PreservesHierarchyAndWhitespaceConstants() {
        RunOnStaThread(() => {
            var functoids = new ObservableCollection<FunctoidInstance>();
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/SenderId" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Interchange/ISA/ISA06" }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/GsVersion" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Interchange/ISA/FunctionGroup/GS/GS08" }
                }
            };
            var constants = new[] {
                new DestinationConstant { NodePath = "Interchange/ISA/ISA01", Value = "00" },
                new DestinationConstant { NodePath = "Interchange/ISA/ISA02", Value = "          " }
            };

            var generator = new XsltMapGenerator(functoids, connections, destinationConstants: constants);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string sourceXml = "<Claim><SenderId>SENDER123</SenderId><GsVersion>005010X223A2</GsVersion></Claim>";
            string outputXml = ExecuteXslt(xsltPayload, sourceXml, ext);

            var doc = XDocument.Parse(outputXml, LoadOptions.PreserveWhitespace);
            var isa = doc.Root?.Element("ISA");
            Assert.NotNull(isa);
            Assert.Equal("00", isa!.Element("ISA01")?.Value);
            Assert.Equal("          ", isa.Element("ISA02")?.Value);
            Assert.Equal("SENDER123", isa.Element("ISA06")?.Value);
            Assert.Equal("005010X223A2", isa.Element("FunctionGroup")?.Element("GS")?.Element("GS08")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_FunctoidUsesActualScriptMethodName() {
        RunOnStaThread(() => {
            var functoid = new FunctoidInstance {
                Id = Guid.NewGuid(),
                Definition = new FunctoidDefinition {
                    Id = 419,
                    Name = "UB04B6FormatedPeriod",
                    InputParametersCount = 2,
                    ScriptTemplate = """
                        // Helper: converts MMDDYY -> CCYYMMDD
                        public static string UB04B6Period(string fromDate, string throughDate) {
                            return $"{fromDate}-{throughDate}";
                        }
                        """
                },
                CustomScriptBody = """
                    // Helper: converts MMDDYY -> CCYYMMDD
                    public static string UB04B6Period(string fromDate, string throughDate) {
                        return $"{fromDate}-{throughDate}";
                    }
                    """,
                // Even if stale synthesized name was present, generator must resolve actual script method name
                CustomMethodName = "Transform_UB04B6FormatedPeriod_419"
            };

            var functoids = new ObservableCollection<FunctoidInstance> { functoid };
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/FromDate" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = functoid.Id, InputIndex = 0 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/ThroughDate" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = functoid.Id, InputIndex = 1 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = functoid.Id },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Output/Period" }
                }
            };

            var generator = new XsltMapGenerator(functoids, connections);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            Assert.Contains("user:UB04B6Period(", xsltPayload);
            Assert.DoesNotContain("Transform_UB04B6FormatedPeriod_419", xsltPayload);

            string outputXml = ExecuteXslt(xsltPayload, "<Claim><FromDate>20260101</FromDate><ThroughDate>20260105</ThroughDate></Claim>", ext);
            var doc = XDocument.Parse(outputXml);
            Assert.Equal("20260101-20260105", doc.Root?.Element("Period")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_CustomizedFunctoidWithReducedParameters_MatchesActualParameterCount() {
        RunOnStaThread(() => {
            var functoid = new FunctoidInstance {
                Id = Guid.NewGuid(),
                Definition = new FunctoidDefinition {
                    Id = 300,
                    Name = "CheckEqual",
                    InputParametersCount = 2, // Original CheckEqual had 2 parameters
                    ScriptTemplate = "public static string CheckEqual(string a, string b) => a == b ? \"true\" : \"false\";"
                },
                CustomScriptBody = """
                    public string f53a(string valueToCompare) {
                        return valueToCompare.Trim().Equals("Y", StringComparison.OrdinalIgnoreCase) ? "A" : "";
                    }
                    """,
                CustomMethodName = "f53a",
                CustomDisplayName = "a53"
            };

            var functoids = new ObservableCollection<FunctoidInstance> { functoid };
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/Flag" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = functoid.Id, InputIndex = 0 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = functoid.Id },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Output/Result" }
                }
            };

            var generator = new XsltMapGenerator(functoids, connections);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string outputXml = ExecuteXslt(xsltPayload, "<Claim><Flag>y</Flag></Claim>", ext);
            var doc = XDocument.Parse(outputXml);
            Assert.Equal("A", doc.Root?.Element("Result")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_RepeatedIndexedDestinationSegments_EmitSeparateElementsWithoutLoopId() {
        RunOnStaThread(() => {
            var functoids = new ObservableCollection<FunctoidInstance>();
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/AdmitDate" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Loop [2300]/DTP[1]/DTP03" }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/DischargeDate" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Loop [2300]/DTP[2]/DTP03" }
                }
            };
            var constants = new[] {
                new DestinationConstant { NodePath = "Loop [2300]/DTP[1]/DTP01", Value = "435" },
                new DestinationConstant { NodePath = "Loop [2300]/DTP[2]/DTP01", Value = "096" }
            };

            var generator = new XsltMapGenerator(functoids, connections, destinationConstants: constants);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string outputXml = ExecuteXslt(
                xsltPayload,
                "<Claim><AdmitDate>199609111402</AdmitDate><DischargeDate>1134</DischargeDate></Claim>",
                ext);

            var doc = XDocument.Parse(outputXml);
            Assert.Equal("Loop", doc.Root!.Name.LocalName);
            Assert.Equal("2300", doc.Root.Attribute("LoopId")?.Value);
            var dtps = doc.Root.Elements("DTP").ToList();
            Assert.Equal(2, dtps.Count);
            Assert.Null(dtps[0].Attribute("LoopId"));
            Assert.Equal("435", dtps[0].Element("DTP01")?.Value);
            Assert.Equal("199609111402", dtps[0].Element("DTP03")?.Value);
            Assert.Equal("096", dtps[1].Element("DTP01")?.Value);
            Assert.Equal("1134", dtps[1].Element("DTP03")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_MultipleDirectWiresThroughPairedGroupChannels_ResolvesEachIndependently() {
        RunOnStaThread(() => {
            var groupId = Guid.NewGuid();
            var functoids = new ObservableCollection<FunctoidInstance>();
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/FirstName" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 1 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 1 },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Out/First" }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/LastName" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 2 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 2 },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Out/Last" }
                }
            };

            var generator = new XsltMapGenerator(functoids, connections);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string outputXml = ExecuteXslt(
                xsltPayload,
                "<Claim><FirstName>John</FirstName><LastName>Doe</LastName></Claim>",
                ext);

            var doc = XDocument.Parse(outputXml);
            Assert.Equal("John", doc.Root?.Element("First")?.Value);
            Assert.Equal("Doe", doc.Root?.Element("Last")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_WireRoutedThroughGroupChannelIntoFunctoid_ResolvesSourceValue() {
        RunOnStaThread(() => {
            var groupId = Guid.NewGuid();
            var upperId = Guid.NewGuid();
            var upperDef = new FunctoidDefinition {
                Name = "Upper",
                InputParametersCount = 1,
                ScriptTemplate = "public string MakeUpper(string val) { return (val ?? string.Empty).ToUpperInvariant(); }"
            };
            var upperInstance = new FunctoidInstance {
                Id = upperId,
                Definition = upperDef,
                CustomMethodName = "MakeUpper",
                CustomScriptBody = upperDef.ScriptTemplate
            };

            var functoids = new ObservableCollection<FunctoidInstance> { upperInstance };
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/City" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 1 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Group, GroupId = groupId, GroupChannelId = 1 },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = upperId, InputIndex = 0 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = upperId },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Out/CityUpper" }
                }
            };

            var generator = new XsltMapGenerator(functoids, connections);
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string outputXml = ExecuteXslt(
                xsltPayload,
                "<Claim><City>centerville</City></Claim>",
                ext);

            var doc = XDocument.Parse(outputXml);
            Assert.Equal("CENTERVILLE", doc.Root?.Element("CityUpper")?.Value);
        });
    }

    [Fact]
    public void CompileAndExecute_FunctoidCallingLogEmit_ForwardsToLogSink() {
        RunOnStaThread(() => {
            var fnId = Guid.NewGuid();
            var fnDef = new FunctoidDefinition {
                Name = "LoggedEcho",
                InputParametersCount = 1,
                ScriptTemplate = "public string LoggedEcho(string val) { LogEmit($\"echo:{val}\", \"INFO\", \"LoggedEcho\"); return val ?? string.Empty; }"
            };
            var fnInstance = new FunctoidInstance {
                Id = fnId,
                Definition = fnDef,
                CustomMethodName = "LoggedEcho",
                CustomScriptBody = fnDef.ScriptTemplate
            };

            var functoids = new ObservableCollection<FunctoidInstance> { fnInstance };
            var connections = new ObservableCollection<MappingConnection> {
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "Claim/Id" },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = fnId, InputIndex = 0 }
                },
                new() {
                    Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = fnId },
                    Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "Out/ClaimId" }
                }
            };

            var logs = new List<(string Message, string Level, string Source)>();
            var generator = new XsltMapGenerator(functoids, connections) {
                LogSinkOverride = (msg, level, source) => logs.Add((msg, level, source))
            };
            string xsltPayload = generator.CompileXsltPayloadPublic();
            object ext = generator.BuildDynamicExtensionObject();

            string outputXml = ExecuteXslt(xsltPayload, "<Claim><Id>C-100</Id></Claim>", ext);
            var doc = XDocument.Parse(outputXml);
            Assert.Equal("C-100", doc.Root?.Element("ClaimId")?.Value);
            Assert.Single(logs);
            Assert.Equal(("echo:C-100", "INFO", "LoggedEcho"), logs[0]);
        });
    }
}

