using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

public sealed class CharacterCard(GameCharacter character, MainViewModel library, string gameId)
{
    public string Name => character.Name;
    public string? VoiceActor => character.VoiceActor;

    // 详情页只显示本地已有的图，缺图就交给占位提示，不再按需下载。
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? PortraitLoader { get; } = Loader(library, gameId, character);

    private static Func<int, CancellationTokenSource, Task<Bitmap?>>? Loader(
        MainViewModel library, string gameId, GameCharacter character)
    {
        string? path = character.LocalImagePath
            ?? (character.Image is { } address ? library.FindCachedCharacterPortraitPath(gameId, address) : null);
        return path is null
            ? null
            : (width, request) => Task.Run(() => File.Exists(path) ? Views.LocalArtwork.Decode(path, width) : null, request.Token);
    }
}
