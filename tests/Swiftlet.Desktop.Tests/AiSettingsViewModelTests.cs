using AwesomeAssertions;
using Mediator;
using Swiftlet.Application.Ai;
using Swiftlet.Desktop.Settings;
using Swiftlet.Desktop.ViewModels.Settings;

namespace Swiftlet.Desktop.Tests;

/// <summary>
/// Tests <see cref="AiSettingsViewModel"/> and the storage of the AI settings.
/// </summary>
public sealed class AiSettingsViewModelTests
{
    /// <summary>
    /// The saved settings.
    /// </summary>
    private readonly DisabledAiSettings _settings = new();

    /// <summary>
    /// The dispatcher.
    /// </summary>
    private readonly FakeDispatcher _dispatcher = new();

    /// <summary>
    /// The dialogs.
    /// </summary>
    private readonly FakeDialogService _dialogs = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="AiSettingsViewModelTests"/> class with handlers that change the
    /// settings like the real ones.
    /// </summary>
    public AiSettingsViewModelTests()
    {
        _dispatcher.On<AssignAiFeatureCommand>(c =>
        {
            _settings.SetAi(_settings.Ai with { Assignments = _settings.Ai.Assignments.With(c.Feature, c.ProfileId) });
            return Unit.Value;
        });
        _dispatcher.On<SetAiOptionsCommand>(c =>
        {
            _settings.SetAi(_settings.Ai with
            {
                AutoClassifyNewMail = c.AutoClassifyNewMail,
                AutoCreateLabels = c.AutoCreateLabels,
            });
            return Unit.Value;
        });
        _dispatcher.On<DeleteAiProfileCommand>(c =>
        {
            _settings.SetAi(_settings.Ai with
            {
                Profiles = [.. _settings.Ai.Profiles.Where(p => p.Id != c.Id)],
                Assignments = new AiAssignments(),
            });
            return Unit.Value;
        });
    }

    /// <summary>
    /// A new installation lists no service and every feature is unset.
    /// </summary>
    [Fact]
    public void Constructor_NoService_EveryFeatureIsUnset()
    {
        var viewModel = Create();

        viewModel.HasProfiles.Should().BeFalse();
        viewModel.Features.Select(f => f.Feature).Should().Equal(Enum.GetValues<AiFeature>());
        viewModel.Features.Should().AllSatisfy(f =>
        {
            f.Selected!.DisplayName.Should().Be("Not set");
            f.Options.Should().ContainSingle();
        });
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        _dispatcher.Requests.Should().BeEmpty("showing the page saves nothing");
    }

    /// <summary>
    /// Saved services are listed, offered to every feature, and the assigned one is selected.
    /// </summary>
    [Fact]
    public void Constructor_SavedServices_AreListedAndSelected()
    {
        var first = Add("One");
        var second = Add("Two");
        _settings.SetAi(_settings.Ai with { Assignments = new AiAssignments(Translation: second.Id) });

        var viewModel = Create();

        viewModel.Profiles.Select(p => p.Name).Should().Equal("One", "Two");
        viewModel.Profiles[0].Summary.Should().Be("api.anthropic.com · m");
        viewModel.Features[0].Options.Select(o => o.DisplayName).Should().Equal("Not set", "One", "Two");
        viewModel.Features[0].Selected!.Code.Should().BeEmpty();
        viewModel.Features[1].Selected!.Code.Should().Be(second.Id.ToString());
        first.Id.Should().NotBe(second.Id);
        _dispatcher.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// Choosing a service for a feature saves it at once, and choosing none takes it away.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Selected_Changed_AssignsThatFeatureOnly()
    {
        var profile = Add("One");
        var viewModel = Create();
        var summary = viewModel.Features[0];

        summary.Selected = summary.Options[1];
        await viewModel.Saving;

        _settings.Ai.Assignments.Should().Be(new AiAssignments(Summary: profile.Id));

        summary.Selected = summary.Options[0];
        await viewModel.Saving;

        _settings.Ai.Assignments.Should().Be(new AiAssignments());
    }

    /// <summary>
    /// A choice that cannot be saved is put back and the problem is shown.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Selected_SaveFails_PutsTheChoiceBack()
    {
        Add("One");
        _dispatcher.On<AssignAiFeatureCommand>(_ => throw new IOException("disk full"));
        var viewModel = Create();
        var summary = viewModel.Features[0];

        summary.Selected = summary.Options[1];
        await viewModel.Saving;

        summary.Selected!.Code.Should().BeEmpty();
        viewModel.ErrorText.Should().Contain("disk full");
        _dispatcher.Sent<AssignAiFeatureCommand>().Should().ContainSingle("putting the choice back is not a new change");
    }

    /// <summary>
    /// The automatic classification needs a service for classifying, and label creation needs the classification.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoClassify_Choices_FollowTheAssignment()
    {
        Add("One");
        var viewModel = Create();
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        var classification = viewModel.Features[3];

        classification.Selected = classification.Options[1];
        await viewModel.Saving;

        viewModel.CanChooseAutoClassify.Should().BeTrue();
        viewModel.CanChooseAutoCreateLabels.Should().BeFalse();
        viewModel.AutoClassifyNewMail = true;
        await viewModel.Saving;
        viewModel.CanChooseAutoCreateLabels.Should().BeTrue();
        _dispatcher.Sent<SetAiOptionsCommand>().Should().ContainSingle()
            .Which.Should().Be(new SetAiOptionsCommand(true, true));
    }

    /// <summary>
    /// Two quick changes are saved one after the other, and a failed save puts back what is stored.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AutoClassifyNewMail_SaveFails_PutsTheSwitchBack()
    {
        _dispatcher.On<SetAiOptionsCommand>(_ => throw new IOException("disk full"));
        var viewModel = Create();

        viewModel.AutoClassifyNewMail = true;
        await viewModel.Saving;

        viewModel.AutoClassifyNewMail.Should().BeFalse();
        viewModel.ErrorText.Should().Contain("disk full");
        _dispatcher.Sent<SetAiOptionsCommand>().Should().ContainSingle("putting the switch back is not a new change");
    }

    /// <summary>
    /// Taking the service of the classification away unticks the automatic classification on the page.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task Selected_ClassificationUnset_UnticksTheAutomaticClassification()
    {
        var profile = Add("One");
        _settings.SetAi(_settings.Ai with
        {
            Assignments = new AiAssignments(Classification: profile.Id),
            AutoClassifyNewMail = true,
        });
        _dispatcher.On<AssignAiFeatureCommand>(c =>
        {
            _settings.SetAi(_settings.Ai with { Assignments = new AiAssignments(), AutoClassifyNewMail = false });
            return Unit.Value;
        });
        var viewModel = Create();
        var classification = viewModel.Features[3];

        classification.Selected = classification.Options[0];
        await viewModel.Saving;

        viewModel.AutoClassifyNewMail.Should().BeFalse();
        viewModel.CanChooseAutoClassify.Should().BeFalse();
        _dispatcher.Sent<SetAiOptionsCommand>().Should().BeEmpty();
    }

    /// <summary>
    /// The Chinese delete question joins the feature names the Chinese way.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DeleteCommand_Chinese_UsesTheChineseListSeparator()
    {
        var profile = Add("One");
        _settings.SetAi(_settings.Ai with { Assignments = new AiAssignments(Summary: profile.Id, Writing: profile.Id) });
        var localizer = TestLocalizer.English();
        localizer.SetPreference("zh-Hans");
        var viewModel = new AiSettingsViewModel(_settings, _dispatcher, _dialogs, localizer);

        await viewModel.DeleteCommand.ExecuteAsync(viewModel.Profiles[0]);

        _dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("摘要、写作辅助");
    }

    /// <summary>
    /// A service saved in the dialog appears on the page, without being assigned.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task AddCommand_Saved_ListsTheService()
    {
        var viewModel = Create();
        _dialogs.AiProfileResult = true;
        _dialogs.OnAiProfile = () => Add("One");

        await viewModel.AddCommand.ExecuteAsync(null);

        _dialogs.AiProfileCalls.Should().Equal((Guid?)null);
        viewModel.Profiles.Should().ContainSingle();
        viewModel.Features.Should().AllSatisfy(f => f.Selected!.Code.Should().BeEmpty());
        _dispatcher.Requests.Should().BeEmpty();
    }

    /// <summary>
    /// Editing opens the dialog for that service.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task EditCommand_Service_OpensItsDialog()
    {
        var profile = Add("One");
        var viewModel = Create();

        await viewModel.EditCommand.ExecuteAsync(viewModel.Profiles[0]);

        _dialogs.AiProfileCalls.Should().Equal(profile.Id);
    }

    /// <summary>
    /// Deleting names the features that lose the service and happens only after agreeing.
    /// </summary>
    /// <returns>A task that completes when the test finished.</returns>
    [Fact]
    public async Task DeleteCommand_AssignedService_AsksWithTheFeatures()
    {
        var profile = Add("One");
        _settings.SetAi(_settings.Ai with { Assignments = new AiAssignments(Summary: profile.Id, Writing: profile.Id) });
        var viewModel = Create();

        await viewModel.DeleteCommand.ExecuteAsync(viewModel.Profiles[0]);

        _dialogs.Confirmations.Should().ContainSingle().Which.Message.Should().Contain("Summarize, Writing help");
        viewModel.Profiles.Should().ContainSingle();

        _dialogs.ConfirmResult = true;
        await viewModel.DeleteCommand.ExecuteAsync(viewModel.Profiles[0]);

        _dispatcher.Sent<DeleteAiProfileCommand>().Should().ContainSingle().Which.Id.Should().Be(profile.Id);
        viewModel.HasProfiles.Should().BeFalse();
        viewModel.Features.Should().AllSatisfy(f => f.Options.Should().ContainSingle());
    }

    /// <summary>
    /// Saved services and assignments are read back, and the file holds the provider by name.
    /// </summary>
    [Fact]
    public void AppSettings_SetAi_IsReadBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var profile = new AiProfile(
                Guid.NewGuid(), "Local", AiProvider.OpenAiCompatible, "http://localhost:11434/v1", "llama", 8_000, "x",
                AiTranslationSegment.Large);
            var value = new AiConfiguration([profile], new AiAssignments(Translation: profile.Id, Classification: profile.Id), true, false);
            var store = new AppSettings(path);
            var changes = 0;
            store.AiChanged += (_, _) => changes++;

            store.SetAi(value);
            store.SetCloseToTray(false);

            new AppSettings(path).Ai.Should().BeEquivalentTo(value);
            File.ReadAllText(path).Should().Contain("\"OpenAiCompatible\"");
            changes.Should().Be(1);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A translation segment size that does not exist becomes the standard one.
    /// </summary>
    /// <param name="stored">The stored value.</param>
    [Theory]
    [InlineData("7")]
    [InlineData("\"Huge\"")]
    [InlineData("null")]
    [InlineData("{\"size\":1}")]
    public void AppSettings_UnknownTranslationSegment_UsesStandard(string stored)
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(
                path,
                $$$"""{"ai":{"profiles":[{"id":"{{{Guid.NewGuid()}}}","name":"A","provider":"Claude","endpoint":"https://a","model":"m","translationSegment":{{{stored}}}}]}}""");

            new AppSettings(path).Ai.Profiles.Should().ContainSingle().Which.TranslationSegment
                .Should().Be(AiTranslationSegment.Standard);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A damaged service and assignments to missing services are dropped; the others stay.
    /// </summary>
    [Fact]
    public void AppSettings_DamagedService_KeepsTheOthers()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var kept = Guid.NewGuid();
            var gone = Guid.NewGuid();
            File.WriteAllText(
                path,
                $$$"""
                {"ai":{"profiles":[
                  {"id":"{{{gone}}}","name":"Bad","provider":"Other","endpoint":"https://a","model":"m"},
                  {"id":"{{{kept}}}","name":"Good","provider":"Claude","endpoint":"https://a","model":"m"}],
                 "assignments":{"summary":"{{{gone}}}","writing":"{{{kept}}}"} } }
                """);

            var ai = new AppSettings(path).Ai;

            ai.Profiles.Should().ContainSingle().Which.Should().Match<AiProfile>(p =>
                p.Name == "Good" && p.MaxInputCharacters == AiConfiguration.DefaultMaxInputCharacters
                && p.TranslationSegment == AiTranslationSegment.Standard);
            ai.Assignments.Should().Be(new AiAssignments(Writing: kept));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// A damaged assignment value only leaves its own feature without a service, and without classifying the automatic
    /// classification is off.
    /// </summary>
    [Fact]
    public void AppSettings_DamagedAssignment_KeepsServicesAndOtherAssignments()
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var kept = Guid.NewGuid();
            File.WriteAllText(
                path,
                $$$"""
                {"ai":{"autoClassifyNewMail":true,
                 "profiles":[{"id":"{{{kept}}}","name":"Good","provider":"Claude","endpoint":"https://a","model":"m"}],
                 "assignments":{"summary":"","translation":7,"writing":"{{{kept}}}"} } }
                """);

            var ai = new AppSettings(path).Ai;

            ai.Profiles.Should().ContainSingle();
            ai.Assignments.Should().Be(new AiAssignments(Writing: kept));
            ai.AutoClassifyNewMail.Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The single service of an earlier version is taken over; when AI was on, every feature uses it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AppSettings_SingleService_IsTakenOver(bool enabled)
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            var flag = enabled ? "true" : "false";
            File.WriteAllText(
                path,
                $$$"""{"ai":{"isEnabled":{{{flag}}},"provider":"Claude","endpoint":"https://api.anthropic.com","model":"m","maxInputCharacters":8000,"confirmedDestination":"Claude|https://api.anthropic.com","autoClassifyNewMail":true,"autoCreateLabels":false}}""");

            var ai = new AppSettings(path).Ai;

            var profile = ai.Profiles.Should().ContainSingle().Which;
            profile.Id.Should().Be(AiProfile.MigratedId);
            profile.Name.Should().Be("m");
            profile.MaxInputCharacters.Should().Be(8000);
            ai.AutoClassifyNewMail.Should().Be(enabled, "without a service it must not start by itself later");
            ai.AutoCreateLabels.Should().BeFalse();
            Enum.GetValues<AiFeature>().Should().AllSatisfy(f => ai.IsAvailable(f).Should().Be(enabled));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Missing, unusable or never agreed to stored values leave no service without losing the other settings.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(",\"ai\":\"text\"")]
    [InlineData(",\"ai\":{\"isEnabled\":true,\"provider\":\"Other\"}")]
    [InlineData(",\"ai\":{\"isEnabled\":true,\"provider\":7,\"endpoint\":\"https://a\",\"model\":\"m\"}")]
    [InlineData(",\"ai\":{\"isEnabled\":true}")]
    [InlineData(",\"ai\":{\"isEnabled\":true,\"provider\":\"Claude\",\"endpoint\":\"https://a\",\"model\":\"m\"}")]
    [InlineData(",\"ai\":{\"profiles\":7}")]
    public void AppSettings_UnusableAi_HasNoService(string stored)
    {
        var path = Path.Combine(Path.GetTempPath(), $"swiftlet-ai-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"closeToTray\":false" + stored + "}");

            var store = new AppSettings(path);

            store.Ai.Profiles.Should().BeEmpty();
            store.Ai.Assignments.Should().Be(new AiAssignments());
            store.CloseToTray.Should().BeFalse();
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Adds a ready Claude service to the settings.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The service.</returns>
    private AiProfile Add(string name)
    {
        var profile = new AiProfile(
            Guid.NewGuid(), name, AiProvider.Claude, "https://api.anthropic.com", "m", 12_000, "Claude|https://api.anthropic.com");
        _settings.SetAi(_settings.Ai with { Profiles = [.. _settings.Ai.Profiles, profile] });
        return profile;
    }

    /// <summary>
    /// Creates the view model in English.
    /// </summary>
    /// <returns>The view model.</returns>
    private AiSettingsViewModel Create()
    {
        return new AiSettingsViewModel(_settings, _dispatcher, _dialogs, TestLocalizer.English());
    }
}
