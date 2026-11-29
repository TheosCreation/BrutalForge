using Brutal.Numerics;
using System.Globalization;
using BrutalForge.Runtime.Scenes;
using BrutalForge.Runtime.DependencyInjection;
using BrutalForge.Runtime.Input;
using Brutal.GlfwApi;
using Microsoft.Extensions.DependencyInjection;

namespace TemplateGame;

public sealed class GameModule : IGameModule
{
    public void ConfigureServices(IServiceCollection services)=>services.AddScoped(_=>new SpinInput());
    public void Register(ComponentRegistry components)=>components.Register<Spin>("TemplateGame.Spin");
    private sealed class SpinInput {public bool TogglePause=>InputState.Pressed(GlfwKey.Space);}
    private sealed class Spin : ISceneBehaviour
    {
        [Inject] private SceneBehaviourContext context=null!;
        [Inject] private SpinInput input=null!;
        private float angle;
        private bool paused;
        private float Speed=>float.Parse(context.Component.Children("property").FirstOrDefault(p=>(string?)p.Property("name")?.Value=="speed")?.Value ?? "1",CultureInfo.InvariantCulture);
        public void Update(float deltaTime)
        {
            if(input.TogglePause) paused=!paused;if(paused) return;
            angle+=deltaTime*Speed;var rotation=floatQuat.CreateFromAxisAngle(float3.UnitY,angle);
            context.Entity.Child("transform")!.SetProperty("rotation",FormattableString.Invariant($"{rotation.X:R} {rotation.Y:R} {rotation.Z:R} {rotation.W:R}"));
        }
    }
}
