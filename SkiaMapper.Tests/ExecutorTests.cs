using Xunit;
using System;
using System.IO;
using System.Collections.Generic;
using System.Xml.Serialization;
using System.Threading.Tasks;
using SkiaMapper.Models;
using SkiaMapper.Roslyn;
using System.Xml.Linq;

namespace SkiaMapper.Tests {
    public static class XmlTestDataReader {
        // Flattens an XML file into a path-value dictionary matching your schema tree mapping keys
        public static Dictionary<string, string> FlattenXmlFile(string filePath, string namespacePrefix = "s0") {
            var result = new Dictionary<string, string>();
            if (!System.IO.File.Exists(filePath)) return result;

            var doc = XDocument.Load(filePath);
            if (doc.Root == null) return result;

            // Traverse the tree recursively to build paths
            FlattenElement(doc.Root, namespacePrefix + ":" + doc.Root.Name.LocalName, result);
            return result;
        }

        private static void FlattenElement(XElement element, string currentPath, Dictionary<string, string> result) {
            if (!element.HasElements) {
                result[currentPath] = element.Value;
                return;
            }

            foreach (var child in element.Elements()) {
                string childPath = $"{currentPath}/{child.Name.LocalName}";
                FlattenElement(child, childPath, result);
            }
        }
    }
    public class ExecutorTests {
        [Fact]
        public async Task ExecuteTransformation_WithActualProjectFiles_EvaluatesSuccessfully() {
            MappingProjectState projectState;
            Dictionary<string, string> actualSourceXmlData;

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string canvasXmlPath = Path.Combine(baseDir, "yy.xml");
            string sourceXmlPath = Path.Combine(baseDir, "SourceProfile.xml");

            if (File.Exists(canvasXmlPath) && File.Exists(sourceXmlPath)) {
                var serializer = new XmlSerializer(typeof(MappingProjectState));
                using (var fileStream = new FileStream(canvasXmlPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var reader = new StreamReader(fileStream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true)) {
                    projectState = (MappingProjectState)serializer.Deserialize(reader)!;
                }
                actualSourceXmlData = XmlTestDataReader.FlattenXmlFile(sourceXmlPath, "s0");
            } else {
                var concatId = Guid.NewGuid();
                projectState = new MappingProjectState {
                    ActiveFunctoids = {
                        new FunctoidInstance {
                            Id = concatId,
                            Definition = new FunctoidDefinition {
                                Id = 100,
                                Name = "Concatenate",
                                InputParametersCount = 2,
                                IsVariable = false,
                                ScriptTemplate = "public static string Concat(string a, string b) => $\"{a} {b}\";"
                            },
                            CustomScriptBody = "public static string Concat(string a, string b) => $\"{a} {b}\";",
                            CustomMethodName = "Concat"
                        }
                    },
                    Connections = {
                        new MappingConnection {
                            Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "s0:SourceUser/FirstName" },
                            Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = concatId, InputIndex = 0 }
                        },
                        new MappingConnection {
                            Source = new ConnectionEndpoint { Type = ConnectionEndpointType.SourceNode, NodePath = "s0:SourceUser/LastName" },
                            Target = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = concatId, InputIndex = 1 }
                        },
                        new MappingConnection {
                            Source = new ConnectionEndpoint { Type = ConnectionEndpointType.Functoid, FunctoidInstanceId = concatId },
                            Target = new ConnectionEndpoint { Type = ConnectionEndpointType.DestinationNode, NodePath = "ns0:DestinationUser/FullName" }
                        }
                    }
                };
                actualSourceXmlData = new Dictionary<string, string> {
                    ["s0:SourceUser/FirstName"] = "JOHN",
                    ["s0:SourceUser/LastName"] = "DOE"
                };
            }

            var executor = new RoslynMapExecutor();
            var result = await executor.ExecuteTransformationAsync(projectState, actualSourceXmlData);

            Assert.NotNull(result);
            Assert.True(result.Count > 0, "The transformation engine completed but returned 0 output mappings.");

            string expectedTargetNode = "ns0:DestinationUser/FullName";
            if (result.TryGetValue(expectedTargetNode, out string evaluatedValue)) {
                Assert.False(string.IsNullOrWhiteSpace(evaluatedValue), "Target element evaluated to an empty string.");
            }
        }
    }
}