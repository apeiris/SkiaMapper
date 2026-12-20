using System.IO;
using System.Xml.Serialization;
using SkiaMapper.Models;
using SkiaMapper.Roslyn;
using Xunit;

namespace SkiaMapper.Tests;

public class FunctoidTests {
    [Fact]
    public void ExtractScriptMethodName_IgnoresCommentsAndFindsActualMethod() {
        string script = """
            // Helper: converts MMDDYY ("091196") or MMDDCCYY ("09111996") -> CCYYMMDD ("19960911")
            // Map to DTP03 ("19960911" or "19960911-19960915")
            public static string UB04B6Period(string fromDate, string throughDate)
            {
                return fromDate ?? string.Empty;
            }
            """;

        string? methodName = FunctoidInstance.ExtractScriptMethodName(script);

        Assert.Equal("UB04B6Period", methodName);
    }

    [Fact]
    public void GetActualMethodName_NeverSynthesizesTransformPrefix_WhenScriptHasMethod() {
        var instance = new FunctoidInstance {
            Definition = new FunctoidDefinition {
                Id = 419,
                Name = "UB04B6FormatedPeriod",
                ScriptTemplate = "public static string UB04B6Period(string a, string b) => a;"
            },
            CustomScriptBody = "public static string UB04B6Period(string a, string b) => a;",
            CustomMethodName = "Transform_UB04B6FormatedPeriod_419"
        };

        Assert.Equal("UB04B6Period", instance.GetActualMethodName());
    }

    [Fact]
    public void IsScriptCustomized_DetectsTemplateModification() {
        const string template = "public static string Trim(string s) => s?.Trim() ?? string.Empty;";
        var instance = new FunctoidInstance {
            Definition = new FunctoidDefinition {
                Id = 120,
                Name = "Trim",
                ScriptTemplate = template
            },
            CustomScriptBody = template
        };

        Assert.False(instance.IsScriptCustomized);

        instance.CustomScriptBody = "public static string CustomTrim(string s) => s?.Trim() ?? string.Empty;";
        Assert.True(instance.IsScriptCustomized);
    }

    [Fact]
    public void FunctoidDefinition_Clone_CreatesIndependentCopy() {
        var original = new FunctoidDefinition {
            Id = 300,
            Name = "CheckEqual",
            CategoryId = 3,
            InputParametersCount = 2,
            IsVariable = false,
            ScriptTemplate = "public static bool CheckEqual(string a, string b) => a == b;"
        };

        var copy = original.Clone();
        copy.InputParametersCount = 5;
        copy.Name = "ModifiedCopy";

        Assert.Equal(2, original.InputParametersCount);
        Assert.Equal("CheckEqual", original.Name);
        Assert.Equal(5, copy.InputParametersCount);
        Assert.Equal("ModifiedCopy", copy.Name);
    }

    [Fact]
    public void FunctoidRename_RoundTripsThroughWorkspaceSerialization() {
        var state = new MappingProjectState {
            ActiveFunctoids = {
                new FunctoidInstance {
                    Definition = new FunctoidDefinition {
                        Id = 300,
                        Name = "CheckEqual",
                        CategoryId = 3,
                        ScriptTemplate = "public static string CheckEqual(string a, string b) => a == b ? \"true\" : \"false\";"
                    },
                    CustomScriptBody = "public static string f53a(string a, string b) => a == b ? \"true\" : \"false\";",
                    CustomMethodName = "f53a",
                    CustomDisplayName = "a53"
                }
            }
        };

        var serializer = new XmlSerializer(typeof(MappingProjectState));
        using var sw = new StringWriter();
        serializer.Serialize(sw, state);

        using var sr = new StringReader(sw.ToString());
        var reloaded = (MappingProjectState?)serializer.Deserialize(sr);

        Assert.NotNull(reloaded);
        var loadedFunctoid = Assert.Single(reloaded!.ActiveFunctoids);
        Assert.Equal("a53", loadedFunctoid.CustomDisplayName);
        Assert.Equal("f53a", loadedFunctoid.CustomMethodName);
        Assert.True(loadedFunctoid.IsScriptCustomized);
        Assert.Equal("f53a", loadedFunctoid.GetActualMethodName());
    }

    [Fact]
    public void FunctoidAnalyzer_DetectsParameterCountAndVariadicFlag() {
        var fixedSig = FunctoidAnalyzer.AnalyzeTemplate("public static string JoinTwo(string a, string b) => a + b;");
        Assert.Equal(2, fixedSig.InitialSlots);
        Assert.False(fixedSig.IsVariable);

        var variadicSig = FunctoidAnalyzer.AnalyzeTemplate("public static string ConcatAll(params string[] items) => string.Concat(items);");
        Assert.True(variadicSig.IsVariable);
        Assert.True(variadicSig.InitialSlots >= 1);
    }

    [Fact]
    public void LoadConfiguration_ReanalyzesCustomizedFunctoidParameterCount() {
        var control = new SkiaMapper.Controls.SkiaMapperControl();
        control.AvailableFunctoids.Add(new FunctoidDefinition {
            Id = 300,
            Name = "CheckEqual",
            InputParametersCount = 2,
            ScriptTemplate = "public static string CheckEqual(string a, string b) => a == b ? \"true\" : \"false\";"
        });

        var state = new MappingProjectState {
            ActiveFunctoids = {
                new FunctoidInstance {
                    Definition = new FunctoidDefinition {
                        Id = 300,
                        Name = "CheckEqual",
                        InputParametersCount = 2,
                        ScriptTemplate = "public static string CheckEqual(string a, string b) => a == b ? \"true\" : \"false\";"
                    },
                    CustomScriptBody = "public string f53a(string valueToCompare) => valueToCompare == \"Y\" ? \"A\" : \"\";",
                    CustomMethodName = "f53a",
                    CustomDisplayName = "a53"
                }
            }
        };

        var serializer = new XmlSerializer(typeof(MappingProjectState));
        using var sw = new StringWriter();
        serializer.Serialize(sw, state);

        bool loaded = control.LoadConfiguration(sw.ToString());

        Assert.True(loaded);
        var loadedFunctoid = Assert.Single(control.ActiveFunctoids);
        Assert.Equal("f53a", loadedFunctoid.CustomMethodName);
        Assert.Equal("a53", loadedFunctoid.CustomDisplayName);
        Assert.Equal(1, loadedFunctoid.Definition.InputParametersCount);
    }

    [Fact]
    public void DuplicateFunctoid_AndReviseParameters_KeepsIndependentParameterCounts() {
        var control = new SkiaMapper.Controls.SkiaMapperControl();
        var originalDef = new FunctoidDefinition {
            Id = 300,
            Name = "CheckEqual",
            InputParametersCount = 2,
            ScriptTemplate = "public static string CheckEqual(string a, string b) => a == b ? \"true\" : \"false\";"
        };
        var original = new FunctoidInstance {
            Definition = originalDef.Clone(),
            CustomScriptBody = originalDef.ScriptTemplate,
            CustomMethodName = "CheckEqual"
        };
        control.ActiveFunctoids.Add(original);

        // Simulate duplicate using cloned Definition
        var duplicate = new FunctoidInstance {
            Definition = original.Definition.Clone(),
            CustomScriptBody = original.CustomScriptBody,
            CustomMethodName = original.CustomMethodName
        };
        control.ActiveFunctoids.Add(duplicate);

        // Revise duplicate to 3 parameters
        duplicate.CustomScriptBody = "public static string CheckThree(string a, string b, string c) => a;";
        control.OnFunctoidScriptModified(duplicate);

        Assert.Equal(3, duplicate.Definition.InputParametersCount);
        Assert.Equal(3, control.GetFunctoidInputCount(duplicate));
        Assert.Equal(2, original.Definition.InputParametersCount);
        Assert.Equal(2, control.GetFunctoidInputCount(original));

        // Re-running modification on original must not reset duplicate's parameter count
        control.OnFunctoidScriptModified(original);
        Assert.Equal(3, duplicate.Definition.InputParametersCount);
        Assert.Equal(2, original.Definition.InputParametersCount);
    }
}

