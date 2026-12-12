using System;
using System.IO;
using CombatOnlyGameModes.Core;
using CombatOnlyGameModes.Features;
using CombatOnlyGameModes.Ui;
using MelvorModLoader;

namespace CombatOnlyGameModes;

/// <summary>
/// Entry point, created by the Melvor Mod Loader. Adds two game modes chosen at character creation: Combat Only
/// and Hardcore Combat Only (combat only and permadeath). The mode of every character is kept in modes.json in
/// the mod's folder, because the game has no game modes of its own.
/// </summary>
public sealed class Mod : IMod
{
    public static string Version { get; } = typeof(Mod).Assembly.GetName().Version?.ToString(3) ?? "?";

    public void OnLoad(ModContext ctx)
    {
        ctx.Log($"Combat Only Game Modes {Version}");
        var services = new ModServices(ctx, new ModeStore(Path.Combine(ctx.Directory, "modes.json"), ctx.Log));

        // the drops of Rebalance also go in before the offline progress at load (Rebalance.Early.cs)
        var rebalance = new Rebalance();
        rebalance.AttachEarly(services);

        // started in this order, stopped in the reverse order
        IFeature[] features =
        [
            new RequirementRelaxer(),
            rebalance,
            new SkillLock(),
            new StartingItems(),
            new Permadeath(),
        ];

        var watcher = new SessionWatcher(services, features);
        watcher.Attach();
        new ModePicker(services).Attach();
        new SaveListLabels(services).Attach();
        new StatusWindow(services, watcher).Attach();
        new ItemBrowser(services, watcher).Attach();
    }
}
