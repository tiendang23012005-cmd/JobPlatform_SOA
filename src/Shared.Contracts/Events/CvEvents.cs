namespace Shared.Contracts.Events;

public sealed record CvReviewedEvent(Guid UserId, Guid? JobId, string Mode) : IntegrationEvent
{
    public override string EventType => "CvReviewed";
}

/// <summary>Phát khi Freelancer tải CV lên để trích xuất bản nháp (không chứa nội dung CV). SchemaVersion = 1.</summary>
public sealed record CvParsedEvent(Guid UserId, string FileType, int TextLength, bool AiUsed) : IntegrationEvent
{
    public override string EventType => "CvParsed";
}

/// <summary>Phát khi hồ sơ được lưu (PUT /users/me). SchemaVersion = 1.</summary>
public sealed record ProfileUpdatedEvent(
    Guid UserId, int SkillCount, int ExperienceCount, int EducationCount, int CompletionPercent) : IntegrationEvent
{
    public override string EventType => "ProfileUpdated";
}
