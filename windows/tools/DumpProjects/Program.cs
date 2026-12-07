using System.Runtime.InteropServices;
using System.Text.Json;
using OpenBoard.Core;

// --import <store> <json>: load a JSON export (such as samples/sample-data.json) into an isolated store.
if (args.Length == 3 && args[0] == "--import")
{
    var summary = StoreClient.ImportJson(args[1], File.ReadAllText(args[2]), "replace");
    Console.WriteLine("imported: " + summary);
    return;
}

var seed = args.Length == 2 && args[0] == "--seed";
var seedTwo = args.Length == 2 && args[0] == "--seed-two";
var path = seed || seedTwo ? args[1] : args.Length > 0 ? args[0] : StoreClient.DefaultStorePath();
Console.WriteLine("store: " + path);
try
{
    if ((seed || seedTwo) && StoreClient.LoadProjects(path).Count == 0)
    {
        StoreClient.CreateProject(path, "Smoke test");
        if (seedTwo)
            StoreClient.CreateProject(path, "Second project");
    }
    var list = StoreClient.LoadProjects(path);
    Console.WriteLine($"count: {list.Count}");
    foreach (var p in list)
        Console.WriteLine($"{p.Id} | {p.Key} | {p.Name}");

    if (list.Count > 0)
    {
        var board = StoreClient.LoadBoard(path, list[0].Id);
        Console.WriteLine($"board: {board.Lanes.Count} lanes, {board.Tasks.Count} tasks, v{board.DataVersion}");
    }
}
catch (Exception ex)
{
    Console.WriteLine("ERR: " + ex);
    Environment.ExitCode = 1;
}
