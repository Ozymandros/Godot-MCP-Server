namespace GodotMCP.Tests.Integration;

/// <summary>
/// Verifies that the Main-first blueprint tools emit valid Godot 4 scene and script files.
/// </summary>
public class MainFirstBlueprintTests : IDisposable
{
    private readonly string _root;
    private readonly IPathResolver _resolver;
    private readonly IGodotFileService _files;
    private readonly SceneSerializer _scenes;
    private readonly SceneGraphService _graph;

    public MainFirstBlueprintTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "GodotMcpBlueprint", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _resolver = new PathResolver(_root);
        _files = new GodotFileService(_resolver);
        _scenes = new SceneSerializer();
        _graph = new SceneGraphService(_files, _scenes, _resolver);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }

        GC.SuppressFinalize(this);
    }

    private string ReadProjectFile(params string[] segments)
        => File.ReadAllText(Path.Combine(new[] { _root }.Concat(segments).ToArray()));

    /// <summary>
    /// In a Godot 4 <c>.tscn</c>, every resource block must be declared before the first node block.
    /// </summary>
    private static void AssertResourcesPrecedeNodes(string sceneText)
    {
        var firstNode = sceneText.IndexOf("[node ", StringComparison.Ordinal);
        firstNode.Should().BeGreaterThan(-1, "the scene must contain at least one node");

        var lastExt = sceneText.LastIndexOf("[ext_resource ", StringComparison.Ordinal);
        var lastSub = sceneText.LastIndexOf("[sub_resource ", StringComparison.Ordinal);

        lastExt.Should().BeLessThan(firstNode, "ext_resource blocks must precede node blocks");
        lastSub.Should().BeLessThan(firstNode, "sub_resource blocks must precede node blocks");
    }

    private static void AssertLoadStepsMatchResourceCount(string sceneText)
    {
        var resourceCount =
            CountOccurrences(sceneText, "[ext_resource ") + CountOccurrences(sceneText, "[sub_resource ");

        var header = sceneText.Split('\n')[0];
        if (resourceCount == 0)
        {
            header.Should().NotContain("load_steps");
            return;
        }

        header.Should().Contain($"load_steps={resourceCount + 1}");
    }

    private static int CountOccurrences(string text, string token)
    {
        var count = 0;
        var index = text.IndexOf(token, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(token, index + token.Length, StringComparison.Ordinal);
        }

        return count;
    }

    [Theory]
    [InlineData("gd", "2d", "Node2D", "scripts/Main.gd")]
    [InlineData("gd", "3d", "Node3D", "scripts/Main.gd")]
    [InlineData("cs", "2d", "Node2D", "scripts/Main.cs")]
    [InlineData("cs", "3d", "Node3D", "scripts/Main.cs")]
    public async Task InitializeProject_ShouldMatchLanguageAndDimension(string language, string gameType, string rootType, string scriptPath)
    {
        var result = await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", language, gameType);
        result.Success.Should().BeTrue();

        var scene = ReadProjectFile("scenes", "Main.tscn");
        AssertResourcesPrecedeNodes(scene);
        AssertLoadStepsMatchResourceCount(scene);

        scene.Should().Contain($"[node name=\"Main\" type=\"{rootType}\"]");
        scene.Should().Contain($"[node name=\"Level\" type=\"{rootType}\" parent=\".\"]");
        scene.Should().Contain($"[node name=\"ObstacleContainer\" type=\"{rootType}\" parent=\".\"]");
        scene.Should().Contain($"path=\"res://{scriptPath}\"");
        scene.Should().EndWith("\n");

        File.Exists(Path.Combine(_root, scriptPath.Replace('/', Path.DirectorySeparatorChar))).Should().BeTrue();

        var mainScript = ReadProjectFile(scriptPath.Replace('/', Path.DirectorySeparatorChar));
        mainScript.Should().Contain(language == "gd" ? $"extends {rootType}" : $"public partial class Main : {rootType}");

        ReadProjectFile("project.godot").Should().Contain("run/main_scene=\"res://scenes/Main.tscn\"");
    }

    [Fact]
    public async Task InitializeProject_WithUi_ShouldCreateHudNodesAndManagerScript()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "2d", includeUi: true))
            .Success.Should().BeTrue();

        var scene = ReadProjectFile("scenes", "Main.tscn");
        AssertResourcesPrecedeNodes(scene);
        AssertLoadStepsMatchResourceCount(scene);

        scene.Should().Contain("[node name=\"Hud\" type=\"CanvasLayer\" parent=\".\"]");
        scene.Should().Contain("[node name=\"ScoreLabel\" type=\"Label\" parent=\"Hud\"]");
        scene.Should().Contain("[node name=\"RestartButton\" type=\"Button\" parent=\"Hud\"]");
        scene.Should().Contain("path=\"res://scripts/UiManager.gd\"");

        File.Exists(Path.Combine(_root, "scripts", "UiManager.gd")).Should().BeTrue();
    }

    [Theory]
    [InlineData("2d", "VisibleOnScreenNotifier2D", "CollisionShape2D", "RectangleShape2D", "Area2D")]
    [InlineData("3d", "VisibleOnScreenNotifier3D", "CollisionShape3D", "BoxShape3D", "Area3D")]
    public async Task CreateSpawnable_ShouldEmitValidSceneWithWiredShapeAndNotifier(
        string gameType,
        string notifierType,
        string shapeNode,
        string shapeResource,
        string areaType)
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", gameType)).Success.Should().BeTrue();

        var result = await GodotTools.CreateSpawnableAsync(_files, _resolver, _root, "Rock");
        result.Success.Should().BeTrue();

        var scene = ReadProjectFile("scenes", "spawnables", "Rock.tscn");
        AssertResourcesPrecedeNodes(scene);
        AssertLoadStepsMatchResourceCount(scene);

        scene.Should().Contain($"[sub_resource type=\"{shapeResource}\" id=\"1\"]");
        scene.Should().Contain($"[node name=\"Rock\" type=\"{areaType}\"]");
        scene.Should().Contain($"[node name=\"{shapeNode}\" type=\"{shapeNode}\" parent=\".\"]");
        scene.Should().Contain("shape = SubResource(\"1\")");
        scene.Should().Contain($"[node name=\"{notifierType}\" type=\"{notifierType}\" parent=\".\"]");

        var script = ReadProjectFile("scenes", "spawnables", "Rock.gd");
        script.Should().Contain($"${notifierType}.screen_exited.connect(_on_screen_exited)");
        script.Should().Contain("queue_free()");
    }

    [Fact]
    public async Task CreateSpawnable_ShouldInjectPackedSceneExportOnce()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "2d")).Success.Should().BeTrue();

        (await GodotTools.CreateSpawnableAsync(_files, _resolver, _root, "Rock")).Success.Should().BeTrue();
        (await GodotTools.CreateSpawnableAsync(_files, _resolver, _root, "Rock")).Success.Should().BeTrue();

        var mainScript = ReadProjectFile("scripts", "Main.gd");
        CountOccurrences(mainScript, "@export var rock_scene: PackedScene").Should().Be(1);
    }

    [Fact]
    public async Task CreateSpawnable_CSharp_ShouldInjectExportInsideClassBody()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "cs", "3d")).Success.Should().BeTrue();
        (await GodotTools.CreateSpawnableAsync(_files, _resolver, _root, "Crate")).Success.Should().BeTrue();

        var mainScript = ReadProjectFile("scripts", "Main.cs");
        mainScript.Should().Contain("    [Export] public PackedScene CrateScene { get; set; }");

        var classIndex = mainScript.IndexOf("public partial class Main", StringComparison.Ordinal);
        var braceIndex = mainScript.IndexOf('{', classIndex);
        mainScript.IndexOf("[Export] public PackedScene CrateScene", StringComparison.Ordinal)
            .Should().BeGreaterThan(braceIndex, "the export must live inside the class body");
    }

    [Fact]
    public async Task CreateActor_Player_ShouldInstanceIntoMainAndAttachCamera()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "2d")).Success.Should().BeTrue();

        var result = await GodotTools.CreateActorAsync(_graph, _scenes, _files, _resolver, _root, "Player", "player");
        result.Success.Should().BeTrue();

        var actorScene = ReadProjectFile("scenes", "actors", "Player.tscn");
        AssertResourcesPrecedeNodes(actorScene);
        AssertLoadStepsMatchResourceCount(actorScene);
        actorScene.Should().Contain("[node name=\"Player\" type=\"CharacterBody2D\"]");
        actorScene.Should().Contain("[node name=\"Camera2D\" type=\"Camera2D\" parent=\".\"]");
        actorScene.Should().Contain("shape = SubResource(\"1\")");

        var mainScene = ReadProjectFile("scenes", "Main.tscn");
        AssertResourcesPrecedeNodes(mainScene);
        mainScene.Should().Contain("path=\"res://scenes/actors/Player.tscn\"");
        mainScene.Should().MatchRegex(@"\[node name=""Player"".*parent=""Level"" instance=ExtResource\(""\d+""\)\]");
    }

    [Fact]
    public async Task CreateActor_ShouldFollowStoredProjectModeWhenOnlyLanguageIsOverridden()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "3d")).Success.Should().BeTrue();

        var result = await GodotTools.CreateActorAsync(_graph, _scenes, _files, _resolver, _root, "Drone", "enemy", language: "gd");
        result.Success.Should().BeTrue();

        var actorScene = ReadProjectFile("scenes", "actors", "Drone.tscn");
        actorScene.Should().Contain("type=\"CharacterBody3D\"");
        actorScene.Should().NotContain("CharacterBody2D");
    }

    [Fact]
    public async Task InitializeProject_ExistingProject_CsLanguage_ShouldAddDotnetSection()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_root, "project.godot"),
            """
            ; Engine configuration file.
            config_version=5

            [application]

            config/name="Legacy"
            run/main_scene="res://scenes/Main.tscn"
            """);

        var result = await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Legacy", "cs", "2d");
        result.Success.Should().BeTrue();

        var projectGodot = ReadProjectFile("project.godot");
        projectGodot.Should().Contain("[dotnet]");
        projectGodot.Should().Contain("project/assembly_name=\"Legacy\"");
        File.Exists(Path.Combine(_root, "scripts", "Main.cs")).Should().BeTrue();
        ReadProjectFile("scenes", "Main.tscn").Should().Contain("path=\"res://scripts/Main.cs\"");
    }

    [Fact]
    public async Task InitializeProject_ReInitWithNewDimension_ShouldRewriteScaffoldAndMetadata()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "2d")).Success.Should().BeTrue();
        ReadProjectFile("scenes", "Main.tscn").Should().Contain("type=\"Node2D\"");
        ReadProjectFile(".gdmcp-meta.json").Should().Contain("\"gameType\":\"2d\"");

        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "3d")).Success.Should().BeTrue();

        var mainScene = ReadProjectFile("scenes", "Main.tscn");
        mainScene.Should().Contain("type=\"Node3D\"");
        mainScene.Should().NotContain("type=\"Node2D\"");
        ReadProjectFile("scripts", "Main.gd").Should().Contain("extends Node3D");
        ReadProjectFile(".gdmcp-meta.json").Should().Contain("\"gameType\":\"3d\"");

        var actor = await GodotTools.CreateActorAsync(_graph, _scenes, _files, _resolver, _root, "Hero", "enemy");
        actor.Success.Should().BeTrue();
        ReadProjectFile("scenes", "actors", "Hero.tscn").Should().Contain("type=\"CharacterBody3D\"");
    }

    [Fact]
    public async Task CreateActor_WhenMainInstancingFails_ShouldReturnFailure()
    {
        (await GodotTools.InitializeProjectAsync(_files, _resolver, _root, "Demo", "gd", "2d")).Success.Should().BeTrue();
        (await GodotTools.CreateActorAsync(_graph, _scenes, _files, _resolver, _root, "Player", "player")).Success.Should().BeTrue();

        var duplicate = await GodotTools.CreateActorAsync(_graph, _scenes, _files, _resolver, _root, "Player", "player");
        duplicate.Success.Should().BeFalse(because: "duplicate Main registration must not report Success=true");
        duplicate.Message.Should().Contain("registering it in Main.tscn failed");
        File.Exists(Path.Combine(_root, "scenes", "actors", "Player.tscn")).Should().BeTrue();
    }
}
