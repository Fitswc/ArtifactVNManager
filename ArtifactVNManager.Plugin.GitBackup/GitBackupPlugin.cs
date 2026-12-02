using System;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Core.Plugins;

namespace ArtifactVNManager.Plugin.GitBackup;

public sealed class GitBackupPlugin : IVnPlugin
{
    public static PluginInfo Info { get; } =
        new("git-backup", "Git 备份", "启用 Git 备份入口。仓库配置和备份恢复将在后续阶段提供。", new Version(0, 1, 0), "Git 备份");

    public Task OnActivatedAsync(CancellationToken lifetime) => Task.CompletedTask;
    public Task OnDeactivatedAsync() => Task.CompletedTask;
}
