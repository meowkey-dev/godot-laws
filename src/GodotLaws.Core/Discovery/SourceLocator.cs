using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace GodotLaws.Core;

public static class SourceLocator
{
    public static SourceLocation? GetLocation(MethodInfo method)
    {
        try
        {
            if (method.Module.Assembly.IsDynamic) return null;
            var assemblyPath = method.Module.Assembly.Location;
            if (string.IsNullOrEmpty(assemblyPath)) return null;
            var pdbPath = Path.ChangeExtension(assemblyPath, ".pdb");
            if (!File.Exists(pdbPath)) return null;
            using var stream = File.OpenRead(pdbPath);
            using var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
            var reader = provider.GetMetadataReader();
            var handle = MetadataTokens.MethodDebugInformationHandle(method.MetadataToken & 0x00ffffff);
            var information = reader.GetMethodDebugInformation(handle);
            foreach (var point in information.GetSequencePoints())
            {
                if (point.IsHidden) continue;
                var documentHandle = point.Document.IsNil ? information.Document : point.Document;
                if (documentHandle.IsNil) continue;
                var document = reader.GetDocument(documentHandle);
                return new(reader.GetString(document.Name), point.StartLine, point.StartColumn);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            BadImageFormatException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            // Symbols are optional; unavailable or incompatible symbols never change verification.
        }
        return null;
    }
}
