using LConnect.AutoProfiler.Application.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LConnect.AutoProfiler.Tests;

public class ProfileRuleEngineTests : IDisposable
{
    private readonly string _dir;
    private readonly string _rulesPath;

    public ProfileRuleEngineTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "lcap-rules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _rulesPath = Path.Combine(_dir, "rules.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ProfileRuleEngine Build()
    {
        var options = new ProfileRuleOptions { RulesFile = _rulesPath };
        return new ProfileRuleEngine(
            new StaticOptionsMonitor<ProfileRuleOptions>(options),
            new FakeHostEnvironment(),
            NullLogger<ProfileRuleEngine>.Instance);
    }

    private void WriteRules(string json) => File.WriteAllText(_rulesPath, json);

    [Fact]
    public void Le_mapping_ignore_la_casse_et_retombe_sur_le_defaut()
    {
        WriteRules("""{"default":"base","mappings":{"cyberpunk2077":"gaming","code":"work"}}""");
        var engine = Build();

        Assert.Equal("gaming", engine.GetProfileNameForProcess("Cyberpunk2077"));
        Assert.Equal("work", engine.GetProfileNameForProcess("code"));
        Assert.Equal("base", engine.GetProfileNameForProcess("inconnu"));
        Assert.Equal("base", engine.GetProfileNameForProcess(""));
    }

    [Fact]
    public void Les_profils_references_incluent_le_defaut_sans_doublon()
    {
        WriteRules("""{"default":"base","mappings":{"a":"gaming","b":"gaming","c":"base"}}""");

        var names = Build().GetReferencedProfileNames();

        Assert.Equal(2, names.Count);
        Assert.Contains("base", names);
        Assert.Contains("gaming", names);
    }

    [Fact]
    public void Une_invalidation_recharge_le_fichier()
    {
        WriteRules("""{"default":"avant","mappings":{}}""");
        var engine = Build();
        Assert.Equal("avant", engine.GetProfileNameForProcess(""));

        WriteRules("""{"default":"apres","mappings":{}}""");
        Assert.Equal("avant", engine.GetProfileNameForProcess(""));   // encore en cache

        engine.InvalidateCache();
        Assert.Equal("apres", engine.GetProfileNameForProcess(""));
    }

    [Fact]
    public void Un_fichier_absent_ne_fait_pas_planter_l_agent()
    {
        var engine = Build();   // aucun rules.json écrit

        Assert.Equal(string.Empty, engine.GetProfileNameForProcess("quoi"));
        Assert.Empty(engine.GetReferencedProfileNames());
    }

    [Fact]
    public void Un_JSON_invalide_ne_fait_pas_planter_l_agent()
    {
        WriteRules("{ ceci n'est pas du JSON");

        Assert.Equal(string.Empty, Build().GetProfileNameForProcess(""));
    }

    private sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; } = value;
        public T Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
