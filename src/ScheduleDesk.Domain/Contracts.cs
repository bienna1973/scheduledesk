namespace ScheduleDesk.Domain;
public readonly record struct TaskId(Guid Value);
public enum Reliability { Mock, Unverified, Verified }
public enum RiskState { Normal, Attention, High, Unknown }
public enum ScheduleTaskKind { Summary, CpmActivity, WbsLevel, Milestone }
public enum ScheduleTaskStatus { NotStarted, InProgress, Complete, AtRisk }
public sealed record ProjectContext(Guid Id, string Code, string Name, string Version, DateOnly DataDate, string ContractDate, Reliability Reliability);

