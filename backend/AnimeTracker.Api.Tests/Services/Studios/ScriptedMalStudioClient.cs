using AnimeTracker.Api.Services.Mal;
using AnimeTracker.Api.Services.Mal.Dto;

namespace AnimeTracker.Api.Tests.Services.Studios;

/// <summary>Stands in for MyAnimeList's read of one anime's studios: records each call, answers
/// what a test scripted for that anime (a 404 as null), and can hold a call open or fail it. An
/// anime nobody scripted fails the call, so an unexpected request shows.</summary>
internal sealed class ScriptedMalStudioClient : IMalStudioClient
{
    private readonly Dictionary<int, MalAnimeNode?> answers = [];

    public List<int> Calls { get; } = [];
    public Func<CancellationToken, Task>? BeforeAnswer { get; set; }
    public Exception? Failure { get; set; }

    public void Answer(int animeId, params (int Id, string Name)[] studios) =>
        answers[animeId] = new MalAnimeNode
        {
            Id = animeId,
            Title = $"Anime {animeId}",
            Studios = studios.Select(s => new MalStudio { Id = s.Id, Name = s.Name }).ToList(),
        };

    public void AnswerNotFound(int animeId) => answers[animeId] = null;

    public async Task<MalAnimeNode?> GetAnimeStudiosAsync(int animeId, CancellationToken ct = default)
    {
        Calls.Add(animeId);
        if (BeforeAnswer is not null)
            await BeforeAnswer(ct);
        if (Failure is not null)
            throw Failure;
        return answers.TryGetValue(animeId, out var node)
            ? node
            : throw new InvalidOperationException($"No MyAnimeList answer scripted for anime {animeId}.");
    }
}
