using Microsoft.UI.Xaml.Media;

namespace OpenBoard_Win;

public sealed class HomeTaskRow(
  string projectId,
  string projectKey,
  string taskId,
  string label,
  string title,
  string section,
  string due = "")
{
  public string ProjectId { get; } = projectId;
  public string ProjectKey { get; } = projectKey;
  public string TaskId { get; } = taskId;
  public string Label { get; } = label;
  public string Title { get; } = title;
  public string Section { get; } = section;
  public string Due { get; } = due;

  public string AccessibleName =>
      $"{Label} {Title}, {Section}" + (string.IsNullOrEmpty(Due) ? "" : $", due {Due}");

  /// <summary>Show due date when available, otherwise the project key.</summary>
  public string DueOrProject => string.IsNullOrEmpty(Due) ? ProjectKey : Due;

  /// <summary>Colored dot: red for overdue, amber for due, blue for in-progress.</summary>
  public Brush StatusBrush => Section switch
  {
      "Overdue" => (Brush)Microsoft.UI.Xaml.Application.Current.Resources["OpenBoardErrorBrush"],
      "Due this week" => (Brush)Microsoft.UI.Xaml.Application.Current.Resources["LaneAccentDoingBrush"],
      _ => (Brush)Microsoft.UI.Xaml.Application.Current.Resources["LaneAccentTodoBrush"],
  };
}
