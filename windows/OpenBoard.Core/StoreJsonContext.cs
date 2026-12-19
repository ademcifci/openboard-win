using System.Text.Json.Serialization;

namespace OpenBoard.Core;

[JsonSerializable(typeof(ProjectSummary))]
[JsonSerializable(typeof(List<ProjectSummary>))]
[JsonSerializable(typeof(BoardSnapshot))]
[JsonSerializable(typeof(SearchSnapshot))]
[JsonSerializable(typeof(ImportSummary))]
[JsonSerializable(typeof(ProjectContext))]
[JsonSerializable(typeof(List<TaskChangeEntry>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(SaveTaskRequest))]
[JsonSerializable(typeof(TaskSummary))]
[JsonSerializable(typeof(CommitDetails))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(List<TaskSummary>))]
[JsonSerializable(typeof(List<PinSummary>))]
[JsonSerializable(typeof(List<LinkSummary>))]
[JsonSerializable(typeof(List<OutsideLink>))]
[JsonSerializable(typeof(SyncStatus))]
[JsonSerializable(typeof(SyncPairCode))]
[JsonSerializable(typeof(SyncPaired))]
[JsonSerializable(typeof(SyncServerCode))]
[JsonSerializable(typeof(SyncServerDevices))]
[JsonSerializable(typeof(List<SyncResult>))]
internal partial class StoreJsonContext : JsonSerializerContext;
