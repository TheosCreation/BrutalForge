using System.Security.Cryptography;

namespace BrutalForge.Runtime.Assets;

// Inline binary assets do not touch the filesystem until a path-based native consumer needs them.
internal sealed class EmbeddedAssetResource
{
    internal byte[] Bytes
    {
        get;
    }
    internal string Extension
    {
        get;
    }
    private readonly Lazy<string> path;
    internal string Path => path.Value;
    internal EmbeddedAssetResource(byte[] bytes, string extension)
    {
        if (extension.Length > 16 || extension.Any(character => character != '.' && !char.IsAsciiLetterOrDigit(character)))
            throw new InvalidDataException("Invalid embedded resource extension.");
        Bytes = bytes.ToArray();
        Extension = extension;
        path = new(Materialize, LazyThreadSafetyMode.ExecutionAndPublication);
    }
    private string Materialize()
    {
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BrutalForge", "EmbeddedAssets");
        Directory.CreateDirectory(directory);
        var target = System.IO.Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Bytes)) + Extension);
        if (File.Exists(target))
            return target;
        var pending = System.IO.Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pending");
        try
        {
            File.WriteAllBytes(pending, Bytes);
            File.Move(pending, target, true);
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
        return target;
    }
}
