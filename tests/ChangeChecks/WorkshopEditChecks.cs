using System.Text;
using SwiftlyS2.Shared;
using Sws2Cs2MapManager.Configuration;
using Sws2Cs2MapManager.Contracts;
using Sws2Cs2MapManager.Services;

internal static class WorkshopEditChecks
{
    public static void Run(Action<bool, string> check)
    {
        var directory = Directory.CreateTempSubdirectory();
        var path = Path.Combine(directory.FullName, "config.jsonc");
        try
        {
            var core = new FakeCore();
            const string example = """
                // JSONC header
                {
                  // unrelated keys must survive
                  "other": { "Available": { "kz_new": 2 } },
                  "sws2-cs2mapmanager": {
                    "Maps": {
                      "Available": {
                        "kz_angina": {
                          "WorkshopId": "3636272568",
                          "CKZ": { "NUB": 6, "PRO": 7 },
                          "VNL": { "NUB": 9, "PRO": 9 }
                        } // ends with a comment containing a comma,
                      }
                    }
                  }
                }
                """;
            File.WriteAllText(path, example.ReplaceLineEndings("\r\n"), new UTF8Encoding(true));
            using var service = new MapManagerService(core, new(), ConfiguredMapReader.ReadAvailable(path, core.Logger), path);
            var tick = new TaskCompletionSource<Action>();
            core.Scheduler.Dispatch = callback => tick.SetResult(callback);
            MapAddResult? reply = null;
            void Add(string name, string id)
            {
                reply = null;
                tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
                service.AddWorkshopMap(name, id, r => reply = r);
                if (reply is null) tick.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult()();
            }
            var bytes = File.ReadAllBytes(path);
            service.ForceWorkshopChange("3636272568", "admin");
            service.ForceWorkshopChange("3798986356", "admin");
            check(bytes.SequenceEqual(File.ReadAllBytes(path)), "Direct changes to listed and unlisted IDs never edit configuration");
            Add("KZ_ANGINA", "101");
            check(reply is { Status: MapAddStatus.DuplicateName, Name: "kz_angina", Value: "3636272568" },
                "Case-insensitive duplicate name reports the original map");
            Add("alias", "003636272568");
            check(reply is { Status: MapAddStatus.DuplicateId, Name: "kz_angina", Value: "3636272568" },
                "Equivalent Workshop IDs report the configured name and ID");
            foreach (var bad in new[] { "", " ", "a:b", "a;quit", "a\nb", "[red]test", new string('x', 97) })
            {
                Add(bad, "123");
                check(reply?.Status == MapAddStatus.Invalid, "Invalid catalog names are rejected");
            }
            Add("ok", "1;quit");
            check(reply?.Status == MapAddStatus.Invalid && bytes.SequenceEqual(File.ReadAllBytes(path)), "Invalid and duplicate edits leave the file untouched");
            var before = service.GetMaps();
            tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
            service.AddWorkshopMap("kz_new", "003798986356", r => reply = r);
            MapAddResult? simultaneous = null;
            service.AddWorkshopMap("second", "202", r => simultaneous = r);
            check(simultaneous?.Status == MapAddStatus.Busy, "Two concurrent writers cannot overwrite each other");
            tick.Task.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult()();
            check(reply?.Status == MapAddStatus.Added && service.GetMaps().Count == 2 && before.Count == 1 &&
                service.GetMaps()[1] is { Name: "kz_new", Value: "3798986356", CkzNubTier: null, CkzProTier: null,
                    VnlNubTier: null, VnlProTier: null }, "Successful addition is immediately visible without invented ratings");
            var edited = File.ReadAllText(path);
            check(edited.Contains("ends with a comment containing a comma,") && edited.Contains("unrelated keys") &&
                edited.Contains("\"CKZ\": { \"NUB\": null, \"PRO\": null }") && edited.Contains("\"VNL\": { \"NUB\": null, \"PRO\": null }") &&
                File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.Preamble) && !edited.Replace("\r\n", "").Contains('\n'),
                "Preserve comments, unrelated keys, CRLF and BOM and write four literal nulls");
            check(service.GetMaps()[0] is { CkzNubTier: 6, CkzProTier: 7, VnlNubTier: 9, VnlProTier: 9 }
                && core.Engine.Commands.Count == 2, "Existing tiers survive and addmap never changes maps");
            foreach (var available in new[] { "{}", "{/*empty*/}", "{\"existing\": 123, /* trailing */}",
                "{\"existing\": /* inside */ {\"WorkshopId\": \"123\"} /* tail */,}", "[]", "[{\"Name\":\"old\",\"WorkshopId\":123},]" })
            {
                File.WriteAllText(path, "{\"SWS2-CS2MAPMANAGER\":{\"maps\":{\"available\":" + available + "}}}");
                Add("中文 名称", "12345");
                check(reply?.Status == MapAddStatus.Added && service.GetMaps()[^1].Name == "中文 名称",
                    $"Append to object or legacy array: {available}");
            }
            foreach (var invalid in new[] { "{", "{}", "{\"sws2-cs2mapmanager\":{\"Maps\":{\"Available\":false}}}", example + "}" })
            {
                File.WriteAllText(path, invalid);
                Add("new", "222");
                check(reply?.Status == MapAddStatus.Failed && invalid == File.ReadAllText(path) &&
                    service.GetMaps()[^1].Name == "中文 名称", "Refuse invalid config without clearing the live catalog");
            }
            check(Directory.GetFiles(directory.FullName).Length == 1, "No temporary files left over");
        }
        finally { directory.Delete(recursive: true); }
    }
}
