using BrutalForge.Runtime.Scenes;
using Microsoft.Extensions.DependencyInjection;

namespace BrutalForge.Modding;

/// <summary>An entry point for a trusted, in-process C# mod. Implement with a public parameterless constructor.</summary>
public interface ICodeMod
{
    /// <summary>Registers scene components each time the host builds a component registry.</summary>
    void RegisterComponents(ComponentRegistry components) => components.RegisterAssembly(GetType().Assembly);

    /// <summary>Registers services for a scene's dependency injection container.</summary>
    void ConfigureScene(IServiceCollection services) { }

    /// <summary>Registers services for a player session, including services that implement player frame phases.</summary>
    void ConfigureSession(IServiceCollection services) { }

    /// <summary>Runs after the host starts a scene, with access to the live world and its scripts.</summary>
    void SceneStarted(SceneWorld world) { }
}
