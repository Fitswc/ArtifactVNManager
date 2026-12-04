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
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? PortraitLoader { get; } = character.LocalImagePath is { } path
        ? (width, request) => Task.Run(() => File.Exists(path) ? Views.LocalArtwork.Decode(path, width) : null, request.Token)
        : character.Image is { } address
        ? (width, request) => library.LoadCharacterPortraitAsync(gameId, address, width, request)
        : null;
}
