namespace EduCore.Domain;

public sealed class Student
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string StudentNumber { get; set; }
    public required string FullName { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Course
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Code { get; set; }
    public required string Title { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Lecturer
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string EmployeeNumber { get; set; }
    public required string FullName { get; set; }
    public required string Email { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Semester
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
}

public sealed class AppUser
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public required string Role { get; set; }
    public bool Active { get; set; } = true;
    public Guid? StudentId { get; set; }
}

public sealed class Exam
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public DateTimeOffset OpensAt { get; set; }
    public DateTimeOffset ClosesAt { get; set; }
    public Guid? ClassId { get; set; }
    public int DurationMinutes { get; set; } = 60;
    public bool Published { get; set; } = true;
}

public sealed class Question
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public required string Prompt { get; set; }
    public string Options { get; set; } = "[]";
    public string? CorrectAnswer { get; set; }
    public bool Multiple { get; set; }
    public decimal Points { get; set; } = 1;
}

public sealed class ExamAttempt
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ExamId { get; set; }
    public Guid StudentId { get; set; }
    public string Status { get; set; } = "Open";
    public string AnswersJson { get; set; } = "{}";
    public long AnswerRevision { get; set; }
    public DateTimeOffset? SavedAt { get; set; }
}

public sealed class ExamSubmission
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public Guid StudentId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public required string AnswersJson { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
    public decimal? Score { get; set; }
    public decimal? MaxScore { get; set; }
}

public sealed class SubmissionReceipt
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid SubmissionId { get; set; }
    public string Status { get; set; } = "Accepted";
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class SubmissionOutbox
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ReceiptId { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GradingFormula
{
    public Guid TenantId { get; set; }
    public int Version { get; set; }
    public decimal AttendanceWeight { get; set; }
    public decimal MidtermWeight { get; set; }
    public decimal FinalWeight { get; set; }
    public string? Expression { get; set; }
    public bool Published { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GradingAudit
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public int Version { get; set; }
    public required string Action { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GradeResult
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid StudentId { get; set; }
    public int FormulaVersion { get; set; }
    public decimal Attendance { get; set; }
    public decimal Midterm { get; set; }
    public decimal Final { get; set; }
    public decimal Total { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PluginCatalog
{
    public required string Id { get; set; }
    public required string Version { get; set; }
    public required string ExtensionPoint { get; set; }
    public required string EndpointKey { get; set; }
    public required string Permission { get; set; }
    public int MinCoreVersion { get; set; }
    public bool Approved { get; set; }
    public string? BaseUrl { get; set; }
    public string? Permissions { get; set; }
    public DateTimeOffset? RegisteredAt { get; set; }
}

public sealed class TenantPlugin
{
    public Guid TenantId { get; set; }
    public required string PluginId { get; set; }
    public string State { get; set; } = "Installed";
    public DateTimeOffset InstalledAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PluginDelivery
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ReceiptId { get; set; }
    public required string PluginId { get; set; }
    public string Status { get; set; } = "Pending";
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
    public string? LastError { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class PluginAudit
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public required string PluginId { get; set; }
    public required string Action { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AdminAuditLog
{
    public long Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public required string Action { get; set; }
    public required string Target { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClassSection
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid CourseId { get; set; }
    public Guid SemesterId { get; set; }
    public Guid? LecturerId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Enrollment
{
    public Guid TenantId { get; set; }
    public Guid ClassId { get; set; }
    public Guid StudentId { get; set; }
    public DateTimeOffset EnrolledAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClassGrade
{
    public Guid TenantId { get; set; }
    public Guid ClassId { get; set; }
    public Guid StudentId { get; set; }
    public decimal? Attendance { get; set; }
    public decimal? Midterm { get; set; }
    public decimal? Final { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ClassMaterial
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ClassId { get; set; }
    public required string Title { get; set; }
    public required string Kind { get; set; }
    public string? Url { get; set; }
    public string? FileName { get; set; }
    public string? StoragePath { get; set; }
    public string? ContentType { get; set; }
    public long? SizeBytes { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class Assignment
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ClassId { get; set; }
    public required string Title { get; set; }
    public string Description { get; set; } = "";
    public DateTimeOffset DueAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AssignmentSubmission
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid AssignmentId { get; set; }
    public Guid StudentId { get; set; }
    public required string Content { get; set; }
    public DateTimeOffset SubmittedAt { get; set; } = DateTimeOffset.UtcNow;
    public string PlagiarismStatus { get; set; } = "Pending";
    public decimal? Similarity { get; set; }
    public int PlagiarismAttempts { get; set; }
    public string? PlagiarismError { get; set; }
    public DateTimeOffset? CheckedAt { get; set; }
}

public sealed class AttendanceSession
{
    public Guid TenantId { get; set; }
    public Guid Id { get; set; }
    public Guid ClassId { get; set; }
    public Guid? OpenedBy { get; set; }
    public DateTimeOffset OpenedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class AttendanceRecord
{
    public Guid TenantId { get; set; }
    public Guid SessionId { get; set; }
    public Guid StudentId { get; set; }
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RiskRule
{
    public Guid TenantId { get; set; }
    public decimal MinProjected { get; set; } = 4.0m;
    public decimal MaxAbsencePct { get; set; } = 20m;
    public int MaxMissing { get; set; } = 2;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
