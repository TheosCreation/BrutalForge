using Brutal.Numerics;
using BrutalForge.Runtime.Documents;

namespace BrutalForge.Editor.Contracts;

// Optional geometry query for authoring tools. Bounds use the selected object's
// native local coordinates, including rendered descendants and off-centre pivots.
public interface ISceneBoundsSource
{
    bool TryGetLocalBounds(AssetNode entity, out float3 min, out float3 max);
    bool TryGetLocalBounds(AssetNode entity, out float3 min, out float3 max, bool includeInactive)
        => TryGetLocalBounds(entity, out min, out max);
}
