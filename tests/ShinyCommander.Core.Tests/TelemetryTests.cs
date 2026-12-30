using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using ShinyCommander.Core.Diagnostics;

namespace ShinyCommander.Core.Tests;

/// <summary>What leaves the computer in a crash report or log line: never a path, a name, a server or an address.</summary>
public class TelemetryTests
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    [Theory]
    [InlineData("Could not find file '/Users/sam/taxes.pdf'.", "Could not find file '<path>'.")]
    [InlineData("Access to the path 'C:\\Users\\sam\\Documents\\a.txt' is denied.", "Access to the path '<path>' is denied.")]
    [InlineData("Access to the path \\\\nas\\share\\x is denied", "Access to the path <path> is denied")]
    [InlineData("Could not find a part of the path /mnt/data/projects/x.", "Could not find a part of the path <path>")]
    [InlineData("Couldn't connect to sftp://sam@nas.local:22/home/sam", "Couldn't connect to <url>")]
    [InlineData("Unauthorized for https://github.com/sam/secret-repo/pulls", "Unauthorized for <url>")]
    [InlineData("'Holiday photos' already exists", "'<name>' already exists")]
    [InlineData("Value cannot be null. (Parameter 'destinationFileName')", "Value cannot be null. (Parameter 'destinationFileName')")]
    [InlineData("No route to host 192.168.1.20", "No route to host <ip>")]
    [InlineData("Mail sam@example.com bounced", "Mail <email> bounced")]
    [InlineData("Opening /home/sam/Secret Folder/taxes 2026.pdf failed", "Opening <path> failed")]
    [InlineData("C:\\Program Files\\Shiny App\\x.dll was locked", "<path> was locked")]
    [InlineData("Copying /data/My Photos/ to the server", "Copying <path> to the server")]
    [InlineData("Moving /data/b c failed", "Moving <path> c failed")]
    [InlineData("Sequence contains no elements", "Sequence contains no elements")]
    [InlineData("Input string was not in a correct format. 1/2 done", "Input string was not in a correct format. 1/2 done")]
    public void Scrub_TakesOutWhatSaysWhatsOnTheComputer(string text, string expected)
        => TelemetryScrubber.Scrub(text).ShouldBe(expected);

    [Fact]
    public void Scrub_TakesOutAPathInTheHomeFolder_SpacesAndAll()
    {
        var file = Path.Combine(Home, "Secret Folder", "taxes-2026.pdf");
        TelemetryScrubber.Scrub($"Opening {file} failed").ShouldBe("Opening <path> failed");
        TelemetryScrubber.Scrub($"Could not find file '{file}'.").ShouldBe("Could not find file '<path>'.");
    }

    [Fact]
    public void Scrub_TakesOutTheHomeFolder_AndTheUsersAndComputersNames()
    {
        var text = $"{Home}{Path.DirectorySeparatorChar}notes in {Environment.MachineName} for {Environment.UserName}";
        var scrubbed = TelemetryScrubber.Scrub(text);

        scrubbed.ShouldNotContain(Home);
        if (Environment.UserName.Length >= 3)
            scrubbed.ShouldNotContain(Environment.UserName, Case.Insensitive);
        if (Environment.MachineName.Length >= 3)
            scrubbed.ShouldNotContain(Environment.MachineName, Case.Insensitive);
    }

    [Fact]
    public void Action_IsTaggedAsUsage_AndScreen_AsAScreen()
    {
        var seen = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == CommanderTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = seen.Add
        };
        ActivitySource.AddActivityListener(listener);

        CommanderTelemetry.Action("Copy", new KeyValuePair<string, object?>("items", 3));
        CommanderTelemetry.Screen("Settings");

        var action = seen.Single(a => a.DisplayName == "Copy");
        action.GetTagItem(CommanderTelemetry.UsageTag).ShouldBe("action");
        action.GetTagItem("items").ShouldBe(3);
        seen.Single(a => a.DisplayName == "Settings").GetTagItem(CommanderTelemetry.UsageTag).ShouldBe("screen");
    }

    [Fact]
    public void Metrics_AreMadeThroughTheMeterFactory()
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var metrics = new CommanderMetrics(services.GetRequiredService<IMeterFactory>());

        long total = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == CommanderTelemetry.SourceName && instrument.Name == "commander.jobs")
                    l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => total += value);
        listener.Start();

        metrics.Jobs.Add(1, new KeyValuePair<string, object?>("kind", "copy"));
        total.ShouldBe(1);
    }
}
