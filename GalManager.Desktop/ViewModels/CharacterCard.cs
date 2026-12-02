using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using GalManager.Core.Library;

namespace GalManager.ViewModels;

public sealed class CharacterCard(GameCharacter character, MainViewModel library, string gameId)
{
    public string Name => character.Name;
    public string? VoiceActor => character.VoiceActor;
    public Func<int, CancellationTokenSource, Task<Bitmap?>>? PortraitLoader { get; } = character.Image is { } address
        ? (width, request) => library.LoadCharacterPortraitAsync(gameId, address, width, request)
        : null;
}
