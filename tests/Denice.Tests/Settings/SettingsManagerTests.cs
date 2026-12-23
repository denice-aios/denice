// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests.Settings;

/// <summary>
/// The real <see cref="ISettingsManager"/>: one manager under both interfaces; reads that stop at the first assigned
/// answer, null included, from the highest provider that accepts the setting (Test, CLI, Diagnostics, Local or Server,
/// Default); a halt that stops the read; saves to the first eligible writable provider, never falling back to another
/// storage category; Describe through the same selection; AtStartup dirty information; and launch inputs checked whole.
/// </summary>
public sealed class SettingsManagerTests
{
    private static readonly SettingsProviderId Local = new("settings.yaml");
    private static readonly SettingsProviderId Default = new("shipped");
    private static readonly SettingsProviderId CommandLine = new("command-line");
    private static readonly SettingsProviderId Diagnostics = new("diagnostics");
    private static readonly SettingsProviderId Test = new("test");
    private static readonly SettingsProviderId ReadThrough = new("read-through");

    // A Local setting that allows null and has a non-null default, so an assigned null is told apart from the default.
    private static readonly Setting<string?> Nullable = new(
        name: "sample.nullable",
        description: "Text whose default is not null.",
        defaultValue: "shipped text",
        parseNonNull: text => new Ok<string?>(text),
        formatNonNull: value => value!,
        validate: value => value is "bad" ? "sample.nullable refuses bad" : null,
        allowsNull: true,
        storage: SettingStorage.Local,
        allowCLI: true,
        timing: SettingTiming.Immediate);

    [Fact]
    public void Production_RegistersOneManager_UnderBothInterfaces_WithLocalThenDefault()
    {
        TestLookup.DeclareSettings([]);
        ISettings read = ServiceLookup.Process.Production<ISettings>();
        ISettingsManager manage = ServiceLookup.Process.Production<ISettingsManager>();

        read.Should().BeSameAs(manage);
        manage.Sources.TakeLast(2).Should().Equal(
            new SettingsProviderInfo(Local, "settings.yaml", Writable: true),
            new SettingsProviderInfo(Default, "shipped", Writable: false));
    }

    [Fact]
    public void ATestLayer_HandsOutItsOneManager_UnderBothInterfaces_TestThenReadThrough()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        ServiceLookup.Get<ISettings>().Should().BeSameAs(ServiceLookup.Get<ISettingsManager>());
        ServiceLookup.Get<ISettingsManager>().Sources.Should().Equal(
            new SettingsProviderInfo(Test, "test", Writable: true),
            new SettingsProviderInfo(ReadThrough, "read-through", Writable: false));
        ServiceLookup.Get<ISettings>().Should().NotBeSameAs(ServiceLookup.Process.Production<ISettings>());
    }

    [Fact]
    public void Read_StopsAtTheFirstAssignedAnswer_FromTheHighestProvider_AndUnassignedPassesThrough()
    {
        var cli = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal);
        var diagnostics = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal);
        var reads = new Dictionary<string, int>(StringComparer.Ordinal);
        ISettingsManager manager = Standalone(
            [Nullable],
            ProviderStub.Create("command-line", cli, new Dictionary<string, int>(StringComparer.Ordinal)),
            ProviderStub.Create("diagnostics", diagnostics, reads),
            new ShippedSettingsProvider());
        var settings = (ISettings)manager;

        settings.Read(Nullable).Should().Be("shipped text");
        manager.Describe(Nullable).From.Should().Be(Default);

        diagnostics[Nullable.Name] = SettingAssignment.Assigned("from the script");
        settings.Read(Nullable).Should().Be("from the script");
        manager.Describe(Nullable).From.Should().Be(Diagnostics);

        cli[Nullable.Name] = SettingAssignment.Assigned("from the command line");
        int before = reads[Nullable.Name];
        settings.Read(Nullable).Should().Be("from the command line");
        manager.Describe(Nullable).From.Should().Be(CommandLine);
        reads[Nullable.Name].Should().Be(before, "a read never asks a provider below the first assigned answer");
    }

    [Fact]
    public void AnAssignedNull_EndsTheRead_AndDefaultIsNotAsked()
    {
        var cli = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal) { [Nullable.Name] = SettingAssignment.Assigned(null) };
        ISettingsManager manager = Standalone([Nullable], ProviderStub.Create("command-line", cli, new Dictionary<string, int>(StringComparer.Ordinal)), new ShippedSettingsProvider());

        ((ISettings)manager).Read(Nullable).Should().BeNull();
        manager.Describe(Nullable).Should().Be(new SettingValue(Nullable, null, CommandLine, null, null));
    }

    [Fact]
    public void TheDefaultProvider_AnswersEveryDeclarationWithItsOwnTypedDefault_AndIsNeverDirty()
    {
        using var bed = SettingsTestBed.Begin();

        bed.Settings.All.Should().Equal(SettingsTestBed.Declarations);
        bed.Settings.All.Should().AllSatisfy(setting =>
        {
            ProviderSettingValue answer = bed.Manager.Inspect(setting, Default);
            answer.Should().Be(new ProviderSettingValue(Default, SettingAssignment.Assigned(setting.DefaultValue), IsDirty: false), setting.Name);
            if (setting.DefaultValue is { } value && !value.GetType().IsValueType)
            {
                answer.Current.Value.Should().BeSameAs(value, "the declaration's own value, never a copy or a parsed text");
            }

            bed.Manager.Describe(setting).Should().Be(
                new SettingValue(setting, setting.DefaultValue, Default, setting.Storage == SettingStorage.Local ? Local : null, null), setting.Name);
        });
    }

    [Fact]
    public void AProviderBelowAnAssignedValueOrAHalt_IsNeverRead()
    {
        var cli = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal) { [Nullable.Name] = SettingAssignment.Assigned(null) };
        ISettingsManager manager = Standalone(
            [Nullable],
            ProviderStub.Create("command-line", cli, new Dictionary<string, int>(StringComparer.Ordinal)),
            ProviderStub.Throwing("diagnostics"),
            new ShippedSettingsProvider());

        ((ISettings)manager).Read(Nullable).Should().BeNull("the assigned null above answers; the provider below, whose read throws, is never asked");
        manager.Describe(Nullable).From.Should().Be(CommandLine);

        using var bed = SettingsTestBed.Begin();
        using TestLayer t = SettingsTestBed.WithTestProvider();
        ServiceLookup.Get<ISettingsManager>().AddProvider(1, ProviderStub.Throwing("command-line"));
        t.Settings(s => s.Halt(SampleSettings.Channel));

        FluentActions.Invoking(() => ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel)).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.channel is halted by the test settings provider.", "the halt stops the read before the provider below, whose read throws");
    }

    [Fact]
    public void Inspect_TellsAnAssignedNullFromAnAssignedEmptyString_AndFromNoAssignment()
    {
        using var bed = SettingsTestBed.Begin();

        bed.Manager.Inspect(SampleSettings.Label, Local).Current.Should().Be(SettingAssignment.Unassigned);
        bed.Manager.Change(SampleSettings.Label, null);
        bed.Manager.Inspect(SampleSettings.Label, Local).Current.Should().Be(SettingAssignment.Assigned(null));
        bed.Manager.Change(SampleSettings.Label, string.Empty);
        bed.Manager.Inspect(SampleSettings.Label, Local).Current.Should().Be(SettingAssignment.Assigned(string.Empty));
        bed.Manager.Inspect(SampleSettings.Label, Default).Current.Should().Be(SettingAssignment.Assigned(null));
    }

    [Fact]
    public void AProviderThatDoesNotAcceptASetting_IsSkipped_EvenWithAnEntry()
    {
        var file = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal) { [SampleSettings.Record.Name] = SettingAssignment.Assigned("kept.mp4") };
        ISettingsManager manager = Standalone(
            [SampleSettings.Record],
            ProviderStub.Create("settings.yaml", file, setting => setting.Storage == SettingStorage.Local),
            new ShippedSettingsProvider());

        ((ISettings)manager).Read(SampleSettings.Record).Should().BeNull("Record has no storage, so the Local provider is not asked");
        manager.Describe(SampleSettings.Record).From.Should().Be(Default);
    }

    [Fact]
    public void AnAssignedValueTheDeclarationRefuses_IsAReadError_NotAReasonToReadDefault()
    {
        var cli = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal) { [Nullable.Name] = SettingAssignment.Assigned("bad") };
        ISettingsManager manager = Standalone([Nullable], ProviderStub.Create("command-line", cli, new Dictionary<string, int>(StringComparer.Ordinal)), new ShippedSettingsProvider());

        FluentActions.Invoking(() => ((ISettings)manager).Read(Nullable)).Should().Throw<InvalidOperationException>()
            .WithMessage("command-line gave sample.nullable the value 'bad', which it refuses: sample.nullable refuses bad");
        FluentActions.Invoking(() => manager.Describe(Nullable)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ProvidersOutOfTheSourceOrder_OrTwoWithOneId_AreRefused()
    {
        var none = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal);
        var reads = new Dictionary<string, int>(StringComparer.Ordinal);

        FluentActions.Invoking(() => Standalone([], new ShippedSettingsProvider(), ProviderStub.Create("command-line", none, reads)))
            .Should().Throw<InvalidOperationException>().WithMessage("The command-line settings provider cannot be placed below the shipped settings provider.");
        FluentActions.Invoking(() => Standalone([], ProviderStub.Create("shipped", none, reads), new ShippedSettingsProvider()))
            .Should().Throw<InvalidOperationException>().WithMessage("Two settings providers have the id shipped.");

        ISettingsManager manager = Standalone([], new ShippedSettingsProvider());
        FluentActions.Invoking(() => manager.AddProvider(1, ProviderStub.Create("diagnostics", none, reads)))
            .Should().Throw<InvalidOperationException>().WithMessage("The diagnostics settings provider cannot be placed below the shipped settings provider.");
        manager.Sources.Select(source => source.Id).Should().Equal(Default);
    }

    [Fact]
    public void AnAdditionalProvider_UsesTheSameContract_AndNoDeclarationChanges()
    {
        var extra = new Dictionary<string, SettingAssignment>(StringComparer.Ordinal) { [SampleSettings.Channel.Name] = SettingAssignment.Assigned("internal") };
        ISettingsManager manager = Standalone([SampleSettings.Channel], new ShippedSettingsProvider());

        manager.AddProvider(0, ProviderStub.Create("extra", extra, new Dictionary<string, int>(StringComparer.Ordinal)));

        ((ISettings)manager).Read(SampleSettings.Channel).Should().Be("internal");
        manager.Sources.Select(source => source.Name).Should().Equal("extra", "shipped");
    }

    [Fact]
    public void Declare_ValidatesDefaults_AndNames_AndReadsOnlyDeclaredSettings()
    {
        ISettingsManager manager = Standalone([], new ShippedSettingsProvider());
        manager.DeclareSettings([SampleSettings.Enabled, SampleSettings.Enabled]);
        manager.DeclareSettings([SampleSettings.Enabled]);
        Setting<bool> sameName = SampleSettings.Enabled with { };
        Setting<string> badDefault = new(
            name: "sample.badDefault",
            description: "A default its own validation refuses.",
            defaultValue: "x",
            parseNonNull: text => new Ok<string>(text),
            formatNonNull: value => value,
            validate: value => string.Equals(value, "x", StringComparison.Ordinal) ? "x is refused" : null,
            allowsNull: false,
            storage: SettingStorage.Local,
            allowCLI: false,
            timing: SettingTiming.Immediate);

        ((ISettings)manager).All.Should().Equal(SampleSettings.Enabled);
        FluentActions.Invoking(() => manager.DeclareSettings([sameName])).Should().Throw<InvalidOperationException>()
            .WithMessage("Two settings are declared with the name sample.enabled: \"Whether the sample runs.\" and \"Whether the sample runs.\".");
        FluentActions.Invoking(() => manager.DeclareSettings([badDefault])).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.badDefault declares a default its own validation refuses: x is refused.");
        FluentActions.Invoking(() => ((ISettings)manager).Read(SampleSettings.Channel)).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.channel is not a declared setting of this settings manager.");
        FluentActions.Invoking(() => ((ISettings)manager).Read(sameName)).Should().Throw<InvalidOperationException>("an equal copy is not the declared object");
        ((ISettings)manager).Find("sample.enabled").Should().BeSameAs(SampleSettings.Enabled);
        ((ISettings)manager).Find("sample.missing").Should().BeNull();
    }

    [Fact]
    public void ADeclaration_ThatAllowsNullForAValueTypeThatHasNone_IsRefused()
    {
        FluentActions.Invoking(() => new Setting<bool>(
                name: "sample.flag",
                description: "A flag.",
                defaultValue: true,
                parseNonNull: _ => new Ok<bool>(true),
                formatNonNull: _ => "true",
                validate: _ => null,
                allowsNull: true,
                storage: SettingStorage.Local,
                allowCLI: false,
                timing: SettingTiming.Immediate))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ADeclaration_ParsesValidatesAndFormats_NullAndEmptyAsDistinct()
    {
        SampleSettings.Label.Parse(null).Should().Be(new Ok<object?>(null));
        SampleSettings.Label.Parse(string.Empty).Should().Be(new Ok<object?>(string.Empty));
        SampleSettings.Label.Parse("null").Should().Be(new Ok<object?>("null"));
        SampleSettings.Label.Format(null).Should().BeNull();
        SampleSettings.Label.Format(string.Empty).Should().Be(string.Empty);
        SampleSettings.Channel.Parse(null).Should().Be(new Refused<object?>("sample.channel cannot be null"));
        SampleSettings.Channel.Validate(null).Should().Be("sample.channel cannot be null");
        SampleSettings.Interval.Parse("0").Should().Be(new Refused<object?>("'0' is not a valid value for sample.checkIntervalHours; use a whole number of hours from 1 to 720"));
        SampleSettings.Interval.Validate("six").Should().NotBeNull("a value of another type is refused");
    }

    [Fact]
    public void Change_SavesTheFirstValue_ToTheEligibleLocalProvider_WithNoEntryYet()
    {
        using var bed = SettingsTestBed.Begin();

        SettingValue saved = bed.Manager.Change(SampleSettings.Channel, "internal").Should().BeOfType<Ok<SettingValue>>().Which.Value;

        saved.Should().Be(new SettingValue(SampleSettings.Channel, "internal", Local, Local, null));
        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
        SettingsTestBed.Read().Should().EndWith("\nsample.channel: internal\n");
    }

    [Fact]
    public void Change_OfAnInvalidValue_IsRefused_AndChangesNothing()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Channel, "internal");

        bed.Manager.Change(SampleSettings.Channel, "beta").Should().Be(new Refused<SettingValue>("'beta' is not a valid value for sample.channel; use pre-release, internal or stable"));
        bed.Manager.ChangeValue(SampleSettings.Interval, TimeSpan.FromHours(721)).Should().BeOfType<Refused<SettingValue>>();
        bed.Manager.Change(SampleSettings.Channel, null).Should().Be(new Refused<SettingValue>("sample.channel cannot be null"));

        bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
        bed.Settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(6));
        SettingsTestBed.Read().Should().EndWith("\nsample.channel: internal\n");
    }

    [Fact]
    public void NullEmptyAndLiteralNull_AreDistinctAssignments_ThatSurviveTheFile()
    {
        using (var bed = SettingsTestBed.Begin())
        {
            bed.Manager.Change(SampleSettings.Label, null).Should().BeOfType<Ok<SettingValue>>();
            bed.Settings.Read(SampleSettings.Label).Should().BeNull();
            bed.Manager.Describe(SampleSettings.Label).From.Should().Be(Local, "an assigned null is the file's answer, not the default");
            SettingsTestBed.Read().Should().EndWith("\nsample.label: null\n");

            bed.Manager.Change(SampleSettings.Label, string.Empty);
            bed.Settings.Read(SampleSettings.Label).Should().BeEmpty();
            SettingsTestBed.Read().Should().EndWith("\nsample.label: \"\"\n");

            bed.Manager.Change(SampleSettings.Label, "null");
            bed.Settings.Read(SampleSettings.Label).Should().Be("null");
            SettingsTestBed.Read().Should().EndWith("\nsample.label: \"null\"\n");
        }

        using var again = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.label: null\nsample.channel: 'internal'\n");
        again.Settings.Read(SampleSettings.Label).Should().BeNull();
        again.Manager.Describe(SampleSettings.Label).From.Should().Be(Local);
    }

    [Fact]
    public void Reset_RemovesTheWritersAssignment_ExposingTheNextSource_AndSucceedsWithNoEntry()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Channel, "internal");

        SettingValue reset = bed.Manager.Reset(SampleSettings.Channel).Should().BeOfType<Ok<SettingValue>>().Which.Value;

        reset.Should().Be(new SettingValue(SampleSettings.Channel, "stable", Default, Local, null));
        bed.Manager.Reset(SampleSettings.Channel).Should().BeOfType<Ok<SettingValue>>();
        SettingsTestBed.Read().Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().OnlyContain(line => line.StartsWith('#'));
    }

    [Fact]
    public void Reset_OfOneSetting_KeepsTheOthersSaved()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Channel, "internal");
        bed.Manager.Change(SampleSettings.Interval, "12");

        bed.Manager.Reset(SampleSettings.Channel).Should().BeOfType<Ok<SettingValue>>()
            .Which.Value.Should().Be(new SettingValue(SampleSettings.Channel, "stable", Default, Local, null));

        bed.Manager.Describe(SampleSettings.Interval).Should().Be(new SettingValue(SampleSettings.Interval, TimeSpan.FromHours(12), Local, Local, null));
        SettingsTestBed.Read().Should().NotContain("sample.channel:").And.EndWith("\nsample.checkIntervalHours: 12\n");
    }

    [Fact]
    public void ANoneSetting_HasNoWriter_SoChangeAndResetAreRefused()
    {
        using var bed = SettingsTestBed.Begin();
        const string Refusal = "sample.record cannot be saved: it has no persistent storage";

        bed.Manager.Change(SampleSettings.Record, "run.mp4").Should().Be(new Refused<SettingValue>(Refusal));
        bed.Manager.Reset(SampleSettings.Record).Should().Be(new Refused<SettingValue>(Refusal));
        bed.Manager.Describe(SampleSettings.Record).Should().Be(new SettingValue(SampleSettings.Record, null, Default, null, null));
    }

    [Fact]
    public void AServerSetting_ReadsItsDefault_AndIsNeverSavedLocally()
    {
        using var bed = SettingsTestBed.Begin();

        bed.Settings.Read(SampleSettings.Server).Should().Be("a");
        bed.Manager.Describe(SampleSettings.Server).WritesTo.Should().BeNull();
        bed.Manager.Change(SampleSettings.Server, "b").Should().Be(new Refused<SettingValue>("sample.server cannot be saved: its Server storage is not available"));
        bed.Settings.Read(SampleSettings.Server).Should().Be("a");
        ServiceLookup.Get<IFileReader>().Exists(SettingsTestBed.FilePath).Should().BeFalse();
    }

    [Fact]
    public void AReadOnlyOverride_StaysSelected_AfterALowerSave_AndDescribeNamesIt()
    {
        using var bed = SettingsTestBed.Begin();
        SettingInputs.AttachCommandLine([new SettingInput("sample.gpuProcess", "in-process", "--sample.gpuProcess")]).Should().BeEmpty();

        SettingValue saved = bed.Manager.Change(SampleSettings.GpuProcess, "own-process").Should().BeOfType<Ok<SettingValue>>().Which.Value;

        saved.Should().Be(new SettingValue(SampleSettings.GpuProcess, "in-process", CommandLine, Local, CommandLine));
        bed.Settings.Read(SampleSettings.GpuProcess).Should().Be("in-process");
        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).Current.Should().Be(SettingAssignment.Assigned("own-process"));
        SettingsTestBed.Read().Should().EndWith("\nsample.gpuProcess: own-process\n");
    }

    [Fact]
    public void Describe_ReportsTheSameValueAndProviderAsRead_AndChangesNothing()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Enabled, "false");

        SettingValue described = bed.Manager.Describe(SampleSettings.Enabled);

        described.Should().Be(new SettingValue(SampleSettings.Enabled, false, Local, Local, null));
        described.Value.Should().Be(bed.Settings.Read(SampleSettings.Enabled));
        bed.Manager.Describe(SampleSettings.Enabled).Should().Be(described);
    }

    [Fact]
    public void AnAtStartupSetting_ReadsItsCurrentValue_AndIsDirtyUntilTheLoadedValueIsSavedAgain()
    {
        using var bed = SettingsTestBed.Begin();
        SettingsTestBed.Write("sample.gpuProcess: in-process\n");
        bed.Settings.Read(SampleSettings.GpuProcess).Should().Be("in-process");
        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).IsDirty.Should().BeFalse();

        bed.Manager.Change(SampleSettings.GpuProcess, "own-process");
        bed.Settings.Read(SampleSettings.GpuProcess).Should().Be("own-process", "Read returns the current value");
        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).Should().Be(
            new ProviderSettingValue(Local, SettingAssignment.Assigned("own-process"), IsDirty: true));

        bed.Manager.Change(SampleSettings.GpuProcess, "in-process");
        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).IsDirty.Should().BeFalse("saving the loaded value again clears dirty");

        bed.Manager.Reset(SampleSettings.GpuProcess);
        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).Should().Be(
            new ProviderSettingValue(Local, SettingAssignment.Unassigned, IsDirty: true));
    }

    [Fact]
    public void Dirty_ComparesPresence_AndOnlyAtStartupSettingsAreTracked()
    {
        using var bed = SettingsTestBed.Begin();

        bed.Manager.Change(SampleSettings.GpuProcess, "own-process");
        bed.Manager.Change(SampleSettings.Channel, "internal");

        bed.Manager.Inspect(SampleSettings.GpuProcess, Local).IsDirty.Should().BeTrue("an assignment equal to the default is still a new assignment");
        bed.Manager.Inspect(SampleSettings.Channel, Local).IsDirty.Should().BeFalse("an Immediate setting keeps no loaded value");
        bed.Manager.Inspect(SampleSettings.GpuProcess, Default).Should().Be(
            new ProviderSettingValue(Default, SettingAssignment.Assigned("own-process"), IsDirty: false));
    }

    [Fact]
    public void TheTestProvider_TakesApplicationWrites_AndOverrides_WithoutChangingTheExistingManager()
    {
        using var bed = SettingsTestBed.Begin();
        bed.Manager.Change(SampleSettings.Channel, "internal");
        string file = SettingsTestBed.Read();

        using (TestLayer t = SettingsTestBed.WithTestProvider())
        {
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Channel).Should().Be("internal");
            ServiceLookup.Get<ISettingsManager>().Describe(SampleSettings.Channel).Should().Be(
                new SettingValue(SampleSettings.Channel, "internal", ReadThrough, Test, null));

            ServiceLookup.Get<ISettingsManager>().Change(SampleSettings.Channel, "pre-release").Should().BeOfType<Ok<SettingValue>>()
                .Which.Value.Should().Be(new SettingValue(SampleSettings.Channel, "pre-release", Test, Test, null));
            t.Settings(s => s.Override(SampleSettings.Label, null).Override(SampleSettings.Server, "b"));
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Label).Should().BeNull();
            ServiceLookup.Get<ISettings>().Read(SampleSettings.Server).Should().Be("b", "Test accepts a Server setting");
            FluentActions.Invoking(() => t.Settings(s => s.Override(SampleSettings.Channel, "beta"))).Should().Throw<InvalidOperationException>()
                .WithMessage("The test's setting was refused: 'beta' is not a valid value for sample.channel*");

            bed.Settings.Read(SampleSettings.Channel).Should().Be("internal");
            bed.Manager.Describe(SampleSettings.Label).From.Should().Be(Default);
            SettingsTestBed.Read().Should().Be(file);
        }
    }

    [Fact]
    public void PassThrough_Halt_AndResetAll_ControlTheTestProvider()
    {
        using var bed = SettingsTestBed.Begin();
        using TestLayer t = SettingsTestBed.WithTestProvider();
        ISettings settings = ServiceLookup.Get<ISettings>();

        t.Settings(s => s.Override(SampleSettings.Channel, "internal").Override(SampleSettings.Enabled, false).Halt(SampleSettings.Interval));
        FluentActions.Invoking(() => settings.Read(SampleSettings.Interval)).Should().Throw<InvalidOperationException>()
            .WithMessage("sample.checkIntervalHours is halted by the test settings provider.");

        t.Settings(s => s.PassThrough(SampleSettings.Channel).PassThrough(SampleSettings.Interval));
        settings.Read(SampleSettings.Channel).Should().Be("stable");
        settings.Read(SampleSettings.Interval).Should().Be(TimeSpan.FromHours(6));
        settings.Read(SampleSettings.Enabled).Should().BeFalse();

        t.Settings(s => s.Halt(SampleSettings.Channel).ResetAll());
        settings.Read(SampleSettings.Channel).Should().Be("stable");
        settings.Read(SampleSettings.Enabled).Should().BeTrue("ResetAll does not restore an earlier override");
    }

    [Fact]
    public void ABaseReadError_StaysAReadError_ThroughReadThrough()
    {
        using TestLayer outer = TestLookup.Begin(Unfaked.Production);
        TestLookup.DeclareSettings([]);
        outer.Settings(s => s.Halt(Find("browser.debugPort")));

        using TestLayer inner = TestLookup.Begin(Unfaked.Production);
        FluentActions.Invoking(() => ServiceLookup.Get<ISettingsManager>().Describe(Find("browser.debugPort"))).Should().Throw<InvalidOperationException>()
            .WithMessage("browser.debugPort is halted by the test settings provider.");
    }

    [Fact]
    public void ATestsInstructions_StayOnItsLayer()
    {
        Setting debugPort = Find("browser.debugPort");
        using (TestLayer t = TestLookup.Begin(Unfaked.Production))
        {
            t.Settings(s => s.Override((Setting<int>)debugPort, 9222));
            ServiceLookup.Get<ISettings>().Read((Setting<int>)debugPort).Should().Be(9222);
        }

        using TestLayer next = TestLookup.Begin(Unfaked.Production);
        ServiceLookup.Get<ISettingsManager>().Describe(debugPort).From.Should().NotBe(Test);
    }

    [Fact]
    public void LaunchInputs_AreCheckedWhole_AndARefusedBatchAttachesNothing()
    {
        using var bed = SettingsTestBed.Begin();

        SettingInputs.AttachCommandLine(
        [
            new SettingInput("sample.gpuProcess", "in-process", "--sample.gpuProcess"),
            new SettingInput("sample.enabled", "false", "--sample.enabled"),
            new SettingInput("sample.recrod", "x", "--sample.recrod"),
            new SettingInput("sample.channel", null, "--settings-null"),
        ]).Should().Equal(
            "--sample.enabled: sample.enabled is not accepted on the command line.",
            "--sample.recrod: 'sample.recrod' is not a setting; the settings are " + string.Join(", ", SettingsTestBed.Declarations.Select(s => s.Name)) + ".",
            "--settings-null: sample.channel is not accepted on the command line.");
        SettingInputs.AttachDiagnostics(
        [
            new SettingInput("sample.label", "a", "Line 3"),
            new SettingInput("sample.label", "b", "Line 4"),
            new SettingInput("sample.channel", null, "Line 5"),
        ]).Should().Equal(
            "Line 3: sample.label is given more than once.",
            "Line 4: sample.label is given more than once.",
            "Line 5: sample.channel cannot be null.");

        bed.Manager.Sources.Select(source => source.Id).Should().Equal(Local, Default);
        bed.Settings.Read(SampleSettings.GpuProcess).Should().Be("own-process");
    }

    [Fact]
    public void LaunchInputs_TakeTheirPlaceInTheSourceOrder_AndOverrideNoneAndServerSettings()
    {
        using var bed = SettingsTestBed.Begin();

        SettingInputs.AttachDiagnostics(
        [
            new SettingInput("sample.record", "script.mp4", "Line 2"),
            new SettingInput("sample.server", "b", "Line 3"),
            new SettingInput("sample.enabled", "false", "Line 4"),
            new SettingInput("sample.label", null, "Line 5"),
        ]).Should().BeEmpty();
        SettingInputs.AttachCommandLine([new SettingInput("sample.record", "cli.mp4", "--sample.record")]).Should().BeEmpty();

        bed.Manager.Sources.Select(source => source.Id).Should().Equal(CommandLine, Diagnostics, Local, Default);
        bed.Settings.Read(SampleSettings.Record).Should().Be("cli.mp4");
        bed.Settings.Read(SampleSettings.Server).Should().Be("b");
        bed.Settings.Read(SampleSettings.Enabled).Should().BeFalse();
        bed.Settings.Read(SampleSettings.Label).Should().BeNull();
        bed.Manager.Describe(SampleSettings.Label).From.Should().Be(Diagnostics);
        bed.Manager.Change(SampleSettings.Enabled, "true").Should().BeOfType<Ok<SettingValue>>()
            .Which.Value.Should().Be(new SettingValue(SampleSettings.Enabled, false, Diagnostics, Local, Diagnostics));
    }

    // A standalone manager over the given declarations and providers, highest first.
    private static ISettingsManager Standalone(IReadOnlyList<Setting> declarations, params ISettingsProvider[] providers)
    {
        ISettings settings = new SettingsManager(declarations, providers);
        return (ISettingsManager)settings;
    }

    // A production declaration, found by name on the current manager.
    private static Setting Find(string name) =>
        ServiceLookup.Get<ISettings>().Find(name).Should().NotBeNull($"{name} is declared").And.Subject.As<Setting>();
}
