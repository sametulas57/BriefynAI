using System.Text.Json;
using MeetingWeb.Models;

namespace MeetingWeb.Services.Ai;

public interface IAiEngine
{
    // Throws NoSpeechException when the transcript holds no speech.
    Task<AiApiResponse?> ProcessMeetingAsync(string audioPath, string? speakersPath, CancellationToken ct = default);

    // Returns the summary; throws AiEngineException(SummaryFailed) when the summary cannot be made.
    Task<AiSummaryData?> SummarizeAsync(string transcript, CancellationToken ct = default);

    // Throws AiEngineException: AnswerRejected for input outside the limits, AnswerFailed when the model call fails.
    Task<JsonElement> AnswerAsync(string question, IReadOnlyList<AiAnswerPassage> passages, CancellationToken ct = default);
}

public sealed record AiAnswerPassage(string Id, string Toplanti, string Tarih, string Tur, string Metin);

public sealed class NoSpeechException : Exception;

public enum AiEngineFailure { SummaryFailed, AnswerRejected, AnswerFailed }

// The in-process engine's own failure; carries no provider response or transcript text.
public sealed class AiEngineException(AiEngineFailure failure) : Exception($"AI engine: {failure}")
{
    public AiEngineFailure Failure { get; } = failure;
}
