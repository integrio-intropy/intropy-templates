// Generates the contract types of the registry messages this system pins.
//
// The build runs it (build/RegistryContracts.targets) whenever
// contracts.lock.json or a vendored schema changes: `intropy message add`
// pins a message and vendors its schema, and this program turns each pin
// into C# under obj/registry/. Nothing generated is checked in; re-pinning
// a message regenerates its type on the next build.
//
//   JSON Schema  one record per message, named by the pin's contract, in the
//                project's root namespace (NJsonSchema, System.Text.Json).
//                The types it nests are prefixed with the contract
//                (OrderReceivedLine), so two messages' schemas never
//                declare one type twice.
//   XSD          one record per message, named by the pin's contract, that
//                carries the XML document as it is: Xml, the document's
//                bytes as the source wrote them (its encoding included), with
//                the schema's target namespace and (for a schema with one
//                global element) its root element as constants. The message
//                travels as XML (application/xml, the bytes as the event's
//                data_base64): a component reads it with XDocument or XPath
//                and never deserializes it.
//                A message the project names in RegistryXmlClasses
//                (<RegistryXmlClasses Include="io.example.orders.received" />
//                in the .csproj) also gets the schema's types, for
//                XmlSerializer, in the namespace <root>.Schemas.<contract>
//                (XmlSchemaClassGenerator).
//
// A contract the project defines by hand, in <contract>.cs next to the
// lock, is not generated: delete that file to switch to the generated type.
//
// The project is forked with the template, so this file is yours to change:
// pin other generator versions, or change their settings, here.
#:package NJsonSchema.CodeGeneration.CSharp@11.6.2
#:package XmlSchemaClassGenerator-beta@3.0.1430
#:property PublishAot=false
#:property ManagePackageVersionsCentrally=false
#:property TreatWarningsAsErrors=false

using System.Text.Json;
using System.Xml.Linq;
using NJsonSchema;
using NJsonSchema.CodeGeneration.CSharp;
using XmlSchemaClassGenerator;

if (args.Length is not (3 or 4))
{
    Console.Error.WriteLine("usage: generate-contracts <contracts.lock.json> <output folder> <root namespace> [<message>;… to generate XSD classes for]");
    return 2;
}
var (lockFile, output, rootNamespace) = (args[0], args[1], args[2]);
var xmlClasses = (args.Length == 4 ? args[3] : "")
    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .ToHashSet(StringComparer.Ordinal);
var projectDir = Path.GetDirectoryName(Path.GetFullPath(lockFile))!;

if (Directory.Exists(output))
    Directory.Delete(output, recursive: true);
Directory.CreateDirectory(output);

using var lockDoc = JsonDocument.Parse(File.ReadAllText(lockFile));
foreach (var pin in lockDoc.RootElement.GetProperty("messages").EnumerateArray())
{
    var message = pin.GetProperty("message").GetString()!;
    var contract = pin.GetProperty("contract").GetString()!;
    var format = pin.GetProperty("format").GetString()!;
    var schemaFile = Path.Combine(projectDir, pin.GetProperty("file").GetString()!);

    // A contract the project already writes by hand (a project from before
    // the generator, or one that chose to) is left to that file: generating
    // it too would declare the type twice. Delete the file to generate it.
    if (File.Exists(Path.Combine(projectDir, $"{contract}.cs")))
    {
        Console.WriteLine($"{contract} <- {message}: hand-written in {contract}.cs, not generated");
        xmlClasses.Remove(message);
        continue;
    }

    if (format.StartsWith("JsonSchema", StringComparison.OrdinalIgnoreCase))
    {
        var schema = await JsonSchema.FromFileAsync(schemaFile);
        var generator = new CSharpGenerator(schema, new CSharpGeneratorSettings
        {
            Namespace = rootNamespace,
            ClassStyle = CSharpClassStyle.Record,
            JsonLibrary = CSharpJsonLibrary.SystemTextJson,
            GenerateDataAnnotations = false,
            TypeNameGenerator = new ContractTypeNames(contract),
        });
        File.WriteAllText(Path.Combine(output, $"{contract}.g.cs"), generator.GenerateFile(contract));
    }
    else if (format.StartsWith("XSD", StringComparison.OrdinalIgnoreCase))
    {
        File.WriteAllText(Path.Combine(output, $"{contract}.g.cs"),
            XmlDocumentRecord(rootNamespace, contract, message, pin.GetProperty("file").GetString()!, schemaFile));
        if (xmlClasses.Remove(message))
        {
            new Generator
            {
                OutputFolder = output,
                NamespaceProvider = new NamespaceProvider { GenerateNamespace = _ => $"{rootNamespace}.Schemas.{contract}" },
            }.Generate([schemaFile]);
        }
    }
    else
    {
        Console.Error.WriteLine($"{message}: no generator for schema format {format}; write its contract type by hand");
        continue;
    }
    Console.WriteLine($"{contract} <- {message} ({format})");
}
foreach (var message in xmlClasses)
{
    Console.Error.WriteLine($"RegistryXmlClasses names {message}, which contracts.lock.json does not pin with an XSD");
    return 1;
}
return 0;

// The record an XML message is carried in: the document, untouched.
static string XmlDocumentRecord(string rootNamespace, string contract, string message, string file, string schemaFile)
{
    XNamespace xs = "http://www.w3.org/2001/XMLSchema";
    var schema = XDocument.Load(schemaFile).Root!;
    var targetNamespace = (string?)schema.Attribute("targetNamespace") ?? "";
    var globalElements = schema.Elements(xs + "element").Select(e => (string?)e.Attribute("name")).OfType<string>().ToList();
    var rootElement = globalElements.Count == 1
        ? $"""


        /// <summary>The document's root element: the one global element the schema declares.</summary>
        public const string RootElement = {Literal(globalElements[0])};
    """
        : "";
    return $$"""
    // <auto-generated>
    // Generated by build/generate-contracts.cs from {{file}}, the schema
    // contracts.lock.json pins for {{message}}. Re-pin the message to change it.
    // </auto-generated>
    #nullable enable

    namespace {{rootNamespace}};

    /// <summary>
    /// Registry message <c>{{message}}</c>: an XML document, carried as it is. It travels as
    /// <see cref="DataContentType"/>, the CloudEvent's data being the document's bytes, and a component
    /// reads it with XDocument or XPath; nothing deserializes it.
    /// </summary>
    /// <param name="Xml">The document's bytes, as the source wrote them: its encoding included.</param>
    public sealed partial record {{contract}}(byte[] Xml)
    {
        /// <summary>The content type the message travels as.</summary>
        public const string DataContentType = "application/xml";

        /// <summary>The schema's target namespace: the namespace of the document's root element.</summary>
        public const string TargetNamespace = {{Literal(targetNamespace)}};{{rootElement}}
    }

    """;
}

static string Literal(string value) => JsonSerializer.Serialize(value);

// Names a message's nested types after its contract: every message's schema
// lands in the one namespace, and schemas commonly share nested names.
sealed class ContractTypeNames(string contract) : DefaultTypeNameGenerator
{
    public override string Generate(JsonSchema schema, string? typeNameHint, IEnumerable<string> reservedTypeNames)
    {
        var name = base.Generate(schema, typeNameHint, reservedTypeNames);
        return name.StartsWith(contract, StringComparison.Ordinal) ? name : contract + name;
    }
}
