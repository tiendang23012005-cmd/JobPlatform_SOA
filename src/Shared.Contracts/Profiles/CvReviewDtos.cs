using System.Text.Json.Serialization;

namespace Shared.Contracts.Profiles;

public static class CvChatLimits
{
    public const int QuestionLength = 500;
    public const int HistoryCount = 6;
    public const int MessageLength = 1000;
    public const int HistoryLength = 4000;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CvReviewRequest(Guid? JobId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CvChatRequest(string? Question, IReadOnlyList<CvChatMessage>? History);

public sealed record CvChatMessage(string Role, string Text);

public sealed record CvReviewResult(int OverallScore, int CompletenessScore, int ClarityScore,
    int SkillsScore, int AchievementsScore, IReadOnlyList<string> Strengths, IReadOnlyList<string> Weaknesses,
    IReadOnlyList<string> Suggestions, IReadOnlyList<string> MissingInformation, CvJobComparison? JobComparison,
    string Mode, int Remaining);

public sealed record CvJobComparison(Guid JobId, string JobTitle, IReadOnlyList<string> MatchedSkills,
    IReadOnlyList<string> MissingSkills, IReadOnlyList<string> RelevantStrengths,
    IReadOnlyList<string> ImprovementSuggestions, string OverallAssessment);

public sealed record CvChatResult(string Answer, string Mode, int Remaining);
