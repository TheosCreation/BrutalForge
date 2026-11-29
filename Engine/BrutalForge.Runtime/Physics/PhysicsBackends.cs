using Brutal.Numerics;

namespace BrutalForge.Runtime.Physics;

public interface IPhysicsWorld3DFactory
{
    string Id
    {
        get;
    }
    string Name
    {
        get;
    }
    PhysicsBackend3D Backend
    {
        get;
    }
    bool Available
    {
        get;
    }
    PhysicsWorldCapabilities3D Capabilities
    {
        get;
    }
    IPhysicsWorld3D Create(float3 gravity);
}

public interface IPhysicsWorld2DFactory
{
    string Id
    {
        get;
    }
    string Name
    {
        get;
    }
    PhysicsBackend2D Backend
    {
        get;
    }
    bool Available
    {
        get;
    }
    PhysicsWorldCapabilities2D Capabilities
    {
        get;
    }
    IPhysicsWorld2D Create(float2 gravity);
}

/// <summary>Creates available physics backends and validates the capabilities required by a caller.</summary>
public static class PhysicsBackends
{
    private const PhysicsWorldCapabilities3D JoltCapabilities =
        PhysicsWorldCapabilities3D.RigidBodies
        | PhysicsWorldCapabilities3D.StaticGeometry
        | PhysicsWorldCapabilities3D.SceneContacts
        | PhysicsWorldCapabilities3D.TriggerContacts
        | PhysicsWorldCapabilities3D.ShapeQueries
        | PhysicsWorldCapabilities3D.CharacterControllers;

    private static readonly Dictionary<string, IPhysicsWorld3DFactory> factories3D = new(StringComparer.OrdinalIgnoreCase)
    {
        ["jolt"] = new JoltFactory()
    };
    private static readonly Dictionary<string, IPhysicsWorld2DFactory> factories2D = new(StringComparer.OrdinalIgnoreCase)
    {
        ["box2d"] = new Box2DFactory()
    };

    public static IReadOnlyList<IPhysicsWorld3DFactory> All3D
    {
        get
        {
            lock (factories3D)
                return factories3D.Values.OrderBy(factory => factory.Id == "jolt" ? 0 : 1).ThenBy(factory => factory.Name, StringComparer.Ordinal).ToArray();
        }
    }
    public static IReadOnlyList<IPhysicsWorld2DFactory> All2D
    {
        get
        {
            lock (factories2D)
                return factories2D.Values.OrderBy(factory => factory.Name, StringComparer.Ordinal).ToArray();
        }
    }

    public static void Register3D(IPhysicsWorld3DFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ValidateId(factory.Id);
        if (!Enum.IsDefined(factory.Backend))
            throw new ArgumentOutOfRangeException(nameof(factory), "The 3D physics backend is unknown.");
        lock (factories3D)
        {
            if (factories3D.ContainsKey(factory.Id))
                throw new InvalidOperationException("3D physics backend already registered: " + factory.Id);
            if (factories3D.Values.Any(value => value.Backend == factory.Backend))
                throw new InvalidOperationException("3D physics backend type already registered: " + factory.Backend);
            factories3D.Add(factory.Id, factory);
        }
    }

    public static void Register2D(IPhysicsWorld2DFactory factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ValidateId(factory.Id);
        if (!Enum.IsDefined(factory.Backend))
            throw new ArgumentOutOfRangeException(nameof(factory), "The 2D physics backend is unknown.");
        lock (factories2D)
        {
            if (factories2D.ContainsKey(factory.Id))
                throw new InvalidOperationException("2D physics backend already registered: " + factory.Id);
            if (factories2D.Values.Any(value => value.Backend == factory.Backend))
                throw new InvalidOperationException("2D physics backend type already registered: " + factory.Backend);
            factories2D.Add(factory.Id, factory);
        }
    }

    public static bool IsAvailable(PhysicsBackend3D backend) => Factory3D(Id(backend))?.Available == true;
    public static bool IsAvailable(PhysicsBackend2D backend) => Factory2D(Id(backend))?.Available == true;
    public static bool IsAvailable3D(string id) => Factory3D(id)?.Available == true;
    public static bool IsAvailable2D(string id) => Factory2D(id)?.Available == true;
    public static PhysicsWorldCapabilities3D Capabilities(PhysicsBackend3D backend) => Factory3D(Id(backend))?.Capabilities ?? PhysicsWorldCapabilities3D.None;
    public static PhysicsWorldCapabilities2D Capabilities(PhysicsBackend2D backend) => Factory2D(Id(backend))?.Capabilities ?? PhysicsWorldCapabilities2D.None;
    public static PhysicsWorldCapabilities3D Capabilities3D(string id) => Factory3D(id)?.Capabilities ?? throw new NotSupportedException($"The {id} 3D physics backend is not installed or ready.");
    public static PhysicsWorldCapabilities2D Capabilities2D(string id) => Factory2D(id)?.Capabilities ?? throw new NotSupportedException($"The {id} 2D physics backend is not installed or ready.");
    public static string Id(PhysicsBackend3D backend) => backend switch
    {
        PhysicsBackend3D.Jolt => "jolt",
        PhysicsBackend3D.Box3D => "box3d",
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown 3D physics backend.")
    };
    public static string Id(PhysicsBackend2D backend) => backend switch
    {
        PhysicsBackend2D.Box2D => "box2d",
        _ => throw new ArgumentOutOfRangeException(nameof(backend), backend, "Unknown 2D physics backend.")
    };

    public static IPhysicsWorld3D Create3D(
        PhysicsBackend3D backend,
        float3 gravity,
        PhysicsWorldCapabilities3D requiredCapabilities = PhysicsWorldCapabilities3D.None)
        => Create3D(Id(backend), gravity, requiredCapabilities);

    public static IPhysicsWorld3D Create3D(
        string id,
        float3 gravity,
        PhysicsWorldCapabilities3D requiredCapabilities = PhysicsWorldCapabilities3D.None)
    {
        EnsureAvailable(id, requiredCapabilities);
        return Factory3D(id)!.Create(gravity);
    }

    public static IPhysicsWorld2D Create2D(
        PhysicsBackend2D backend,
        float2 gravity,
        PhysicsWorldCapabilities2D requiredCapabilities = PhysicsWorldCapabilities2D.None)
        => Create2D(Id(backend), gravity, requiredCapabilities);

    public static IPhysicsWorld2D Create2D(
        string id,
        float2 gravity,
        PhysicsWorldCapabilities2D requiredCapabilities = PhysicsWorldCapabilities2D.None)
    {
        EnsureAvailable(id, requiredCapabilities);
        return Factory2D(id)!.Create(gravity);
    }

    public static void EnsureAvailable(PhysicsBackend3D backend, PhysicsWorldCapabilities3D requiredCapabilities) => EnsureAvailable(Id(backend), requiredCapabilities);
    public static void EnsureAvailable(PhysicsBackend2D backend, PhysicsWorldCapabilities2D requiredCapabilities) => EnsureAvailable(Id(backend), requiredCapabilities);

    public static void EnsureAvailable(string id, PhysicsWorldCapabilities3D requiredCapabilities)
    {
        var factory = Factory3D(id);
        if (factory?.Available != true)
            throw new NotSupportedException($"The {id} 3D physics backend is not installed or ready.");
        var capabilities = factory.Capabilities;
        var missing = requiredCapabilities & ~capabilities;
        if (missing != PhysicsWorldCapabilities3D.None)
            throw new NotSupportedException($"The {id} 3D physics backend does not provide required capabilities: {missing}.");
    }

    public static void EnsureAvailable(string id, PhysicsWorldCapabilities2D requiredCapabilities)
    {
        var factory = Factory2D(id);
        if (factory?.Available != true)
            throw new NotSupportedException($"The {id} 2D physics backend is not installed or ready.");
        var capabilities = factory.Capabilities;
        var missing = requiredCapabilities & ~capabilities;
        if (missing != PhysicsWorldCapabilities2D.None)
            throw new NotSupportedException($"The {id} 2D physics backend does not provide required capabilities: {missing}.");
    }

    private static IPhysicsWorld3DFactory? Factory3D(string id)
    {
        lock (factories3D)
            return factories3D.GetValueOrDefault(id);
    }
    private static IPhysicsWorld2DFactory? Factory2D(string id)
    {
        lock (factories2D)
            return factories2D.GetValueOrDefault(id);
    }
    private static void ValidateId(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 80 || !char.IsAsciiLetterOrDigit(id[0]) || id.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not '.' and not '-'))
            throw new ArgumentException("Physics backend IDs must be short lowercase identifiers.", nameof(id));
    }

    private sealed class JoltFactory : IPhysicsWorld3DFactory
    {
        public string Id => "jolt";
        public string Name => "Jolt";
        public PhysicsBackend3D Backend => PhysicsBackend3D.Jolt;
        public bool Available => true;
        public PhysicsWorldCapabilities3D Capabilities => JoltCapabilities;
        public IPhysicsWorld3D Create(float3 gravity) => new JoltWorld(gravity);
    }

    private sealed class Box2DFactory : IPhysicsWorld2DFactory
    {
        public string Id => "box2d";
        public string Name => "Box2D";
        public PhysicsBackend2D Backend => PhysicsBackend2D.Box2D;
        public bool Available => true;
        public PhysicsWorldCapabilities2D Capabilities => PhysicsWorldCapabilities2D.None;
        public IPhysicsWorld2D Create(float2 gravity) => new Box2DWorld(gravity);
    }
}
