using Textra.App;
using Textra.Engine;

internal static class RecoveryChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("textra-recovery-");
        var previous = Environment.GetEnvironmentVariable("TEXTRA_DATA");
        try
        {
            Environment.SetEnvironmentVariable("TEXTRA_DATA", temp.FullName);
            var project = ProjectTemplate.Create(Path.Combine(temp.FullName, "project"), "Demo", "Guide");
            var manual = project.Load(project.ManualNames().Single());
            var document = new TopicDocument(manual, project);
            const string topic = "index.md";
            var file = document.FileOf(topic);
            File.WriteAllText(file, "---\nid: home\n---\nexternal");
            var history = new LocalHistory(project.Root);
            history.Draft(file, "mine");
            try
            {
                document.WriteBody(topic, "mine", "original");
                throw new InvalidOperationException("Stale save accepted");
            }
            catch (IOException) { }
            check(File.ReadAllText(file).EndsWith("external") && history.Entries().Single().Draft,
                "Preserve external edits and the unsaved draft");
            document.WriteBody(topic, "mine", "external");
            check(Text.Read(file) == "---\nid: home\n---\nmine", "Keep current topic metadata");
            var previousVersion = history.Entries().Single();
            check(!previousVersion.Pending, "Successful save clears draft");
            history.Restore(previousVersion);
            check(File.ReadAllText(file).EndsWith("external"), "Restore previous version");
            var baseline = document.WriteBody(topic, "\r\nfirst\r\nsecond", "external");
            check(baseline == TopicDocument.ForEditor(SourceText.Analyze(Text.Read(file)), baseline).Body, "Compare saves to the actual normalized disk body");
            for (int i = 0; i < 3; i++)
                baseline = document.WriteBody(topic, baseline + "!", baseline);
            check(Text.Read(file) == "---\nid: home\n---\n\nfirst\nsecond!!!", "Repeated saves must not duplicate blank lines");
            document.WriteBody(topic, "next", baseline);
            Console.WriteLine("Passed external edit, draft and local history checks.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEXTRA_DATA", previous);
            temp.Delete(true);
        }
    }
}
