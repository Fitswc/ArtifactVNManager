using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

public sealed class CharacterCard(GameCharacter character)
{
    public string Name => character.Name;
    public string? VoiceActor => character.VoiceActor;

    // 路径由 metadata/presentation 记录（已展开成绝对路径），不再按目录约定推导。
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? PortraitLoader { get; } = character.LocalImagePath is { } path
        ? (width, request) => Task.Run(() => File.Exists(path) ? Views.LocalArtwork.Decode(path, width) : null, request.Token)
        : null;
}
