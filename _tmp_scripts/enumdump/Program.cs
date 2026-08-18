using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

class Program
{
    static void Main(string[] args)
    {
        string[] dlls = args.Length > 0
            ? args
            : new[] { "acmgd.dll", "acdbmgd.dll", "accoremgd.dll" };

        foreach (string dll in dlls)
        {
            string path = Path.IsPathRooted(dll) ? dll : Path.Combine(AppContext.BaseDirectory, dll);
            if (!File.Exists(path)) { Console.WriteLine($"MISSING: {path}"); continue; }

            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();

            foreach (var tdHandle in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(tdHandle);
                string ns = md.GetString(td.Namespace);
                string name = md.GetString(td.Name);
                if (ns == "Autodesk.AutoCAD.Runtime" && name == "ErrorStatus")
                {
                    var fields = new List<string>();
                    foreach (var fh in td.GetFields())
                    {
                        var fd = md.GetFieldDefinition(fh);
                        if ((fd.Attributes & System.Reflection.FieldAttributes.Literal) != 0)
                            fields.Add(md.GetString(fd.Name));
                    }
                    Console.WriteLine($"== {Path.GetFileName(dll)} {ns}.{name} ({fields.Count} members) ==");
                    Console.WriteLine(string.Join(", ", fields));
                }
            }

            // also dump constructors of PromptSelectionResult and SelectionSet members
            foreach (var tdHandle in md.TypeDefinitions)
            {
                var td = md.GetTypeDefinition(tdHandle);
                string ns = md.GetString(td.Namespace);
                string name = md.GetString(td.Name);
                if (ns == "Autodesk.AutoCAD.EditorInput" && (name == "PromptSelectionResult" || name == "SelectionSet"))
                {
                    Console.WriteLine($"== {Path.GetFileName(dll)} {ns}.{name} ==");
                    foreach (var mh in td.GetMethods())
                    {
                        var m = md.GetMethodDefinition(mh);
                        if (md.GetString(m.Name) == ".ctor")
                        {
                            var sig = m.DecodeSignature(new SigProvider(), null);
                            Console.WriteLine("  .ctor(" + string.Join(", ", sig.ParameterTypes) + ")");
                        }
                    }
                    foreach (var ph in td.GetProperties())
                    {
                        var p = md.GetPropertyDefinition(ph);
                        Console.WriteLine("  prop " + md.GetString(p.Name));
                    }
                }
            }
        }
    }

    class SigProvider : ISignatureTypeProvider<string, object>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, System.Collections.Immutable.ImmutableArray<string> typeArguments)
            => genericType + "<" + string.Join(",", typeArguments) + ">";
        public string GetGenericMethodParameter(object genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var td = reader.GetTypeDefinition(handle);
            return reader.GetString(td.Namespace) + "." + reader.GetString(td.Name);
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var tr = reader.GetTypeReference(handle);
            return reader.GetString(tr.Namespace) + "." + reader.GetString(tr.Name);
        }
        public string GetTypeFromSpecification(MetadataReader reader, object genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
        {
            var ts = reader.GetTypeSpecification(handle);
            return ts.DecodeSignature(this, genericContext);
        }
    }
}
