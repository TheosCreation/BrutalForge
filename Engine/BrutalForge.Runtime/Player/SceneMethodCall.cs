using System.Text;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Runtime.Player;

/// <summary>A request to invoke one public method on a live scene component.</summary>
public sealed record SceneMethodCall(string ObjectId, int ComponentIndex, string MethodId, string[] Arguments)
{
    public string Encode()
    {
        var node = new AssetNode("call", new AssetProperty("object", ObjectId), new AssetProperty("component", ComponentIndex), new AssetProperty("method", MethodId));
        foreach (var argument in Arguments)
            node.Add(new AssetNode("argument", argument));
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(node.ToJson()));
    }
    public static SceneMethodCall Decode(string encoded)
    {
        var node = AssetNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
        if (node.Name != "call")
            throw new InvalidDataException("Unsupported scene method call.");
        return new((string)node.Property("object")!, (int)node.Property("component")!, (string)node.Property("method")!, node.Children("argument").Select(argument => argument.Value).ToArray());
    }
}
