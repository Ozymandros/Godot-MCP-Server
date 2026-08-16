using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using GodotMCP.Core.Interfaces;
using GodotMCP.Core.Models;
using GodotMCP.Core.ProjectSettings;
using ModelContextProtocol.Server;

namespace GodotMCP.Application.Tools;

public static partial class GodotTools
{
    private const string ProjectMetadataFileName = ".gdmcp-meta.json";

    /// <summary>
    /// Creates a new Godot project structure and minimal <c>project.godot</c> file.
    /// </summary>
    /// <param name="fileService">File abstraction for project I/O.</param>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectPath">Project directory (absolute path or path relative to the configured project root).</param>
    /// <param name="projectName">Project display name.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result describing project creation status.</returns>
    [McpServerTool(Name = "create_godot_project"), Description("Create a new Godot 4.x project at the current working directory.")]
    public static async Task<ToolResult> CreateGodotProjectAsync(
        IGodotFileService fileService,
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("The name of the Godot project."), Required] string projectName,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectName) || IsBlank(projectPath))
        {
            return Invalid("projectPath and projectName are required.");
        }
        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFilePath = Path.Combine(baseDir, "project.godot");
        if (File.Exists(projectFilePath))
        {
            return new ToolResult(false, "A project.godot already exists.");
        }

        const string mainSceneRelativePath = "scenes/Main.tscn";
        const string mainSceneResPath = "res://scenes/Main.tscn";

        var content = $$"""
; Engine configuration file.
; It's best edited using the editor UI and not directly.

config_version=5

[application]

config/name="{{projectName}}"
run/main_scene="{{mainSceneResPath}}"

[dotnet]
project/assembly_name="{{projectName}}"
""";
        try
        {
            Directory.CreateDirectory(Path.Combine(baseDir, "scenes"));
            Directory.CreateDirectory(Path.Combine(baseDir, "scripts"));
            Directory.CreateDirectory(Path.Combine(baseDir, "addons"));
            await File.WriteAllTextAsync(projectFilePath, content, cancellationToken).ConfigureAwait(false);
            await WriteDefaultMainSceneAsync(baseDir, mainSceneRelativePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ToolResult(false, $"Failed to create project files: {ex.Message}");
        }
        return new ToolResult(true, $"Project '{projectName}' created.");
    }

    // Helper: create a minimal project.godot at the specified baseDir.
    private static async Task<ToolResult> CreateProjectFileAtAsync(string baseDir, string projectName, CancellationToken cancellationToken = default)
    {
        var projectFilePath = Path.Combine(baseDir, "project.godot");
        if (File.Exists(projectFilePath))
        {
            return new ToolResult(false, "A project.godot already exists.");
        }

        const string mainSceneRelativePath = "scenes/Main.tscn";
        const string mainSceneResPath = "res://scenes/Main.tscn";

        var content = "; Engine configuration file.\n; It's best edited using the editor UI and not directly.\n\nconfig_version=5\n\n[application]\n\nconfig/name=\"" + projectName + "\"\nrun/main_scene=\"" + mainSceneResPath + "\"\n\n[dotnet]\nproject/assembly_name=\"" + projectName + "\"\n";

        try
        {
            Directory.CreateDirectory(Path.Combine(baseDir, "scenes"));
            Directory.CreateDirectory(Path.Combine(baseDir, "scripts"));
            Directory.CreateDirectory(Path.Combine(baseDir, "addons"));
            await File.WriteAllTextAsync(projectFilePath, content, cancellationToken).ConfigureAwait(false);
            await WriteDefaultMainSceneAsync(baseDir, mainSceneRelativePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ToolResult(false, $"Failed to create project files: {ex.Message}");
        }

        return new ToolResult(true, $"Project '{projectName}' created.");
    }

    // Helper: set or insert a key value inside a project.godot located at baseDir.
    private static Task SetProjectConfigValueAsync(string baseDir, string section, string key, string value, CancellationToken cancellationToken = default) =>
        ProjectGodotMerger.SetSectionKeyAsync(baseDir, section, key, value, cancellationToken);

    // Helper: remove a key from a project.godot located at baseDir.
    private static Task RemoveProjectConfigKeyAsync(string baseDir, string section, string key, CancellationToken cancellationToken = default) =>
        ProjectGodotMerger.RemoveSectionKeyAsync(baseDir, section, key, cancellationToken);

    private static Task WriteDefaultMainSceneAsync(string baseDir, string sceneRelativePath, CancellationToken cancellationToken = default)
    {
        var scenePath = Path.Combine(baseDir, sceneRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var scene = new TscnBuilder();
        scene.AddNode("Main", "Node2D");
        return File.WriteAllTextAsync(scenePath, scene.Build(), cancellationToken);
    }

    /// <summary>
    /// Builds Godot 4 <c>.tscn</c> text with resource blocks emitted before node blocks and an accurate load step count.
    /// </summary>
    private sealed class TscnBuilder
    {
        private readonly List<string> _extResources = new();
        private readonly List<string> _subResources = new();
        private readonly List<string> _nodes = new();

        public string AddExtResource(string type, string resPath)
        {
            var id = (_extResources.Count + 1).ToString(CultureInfo.InvariantCulture);
            _extResources.Add($"[ext_resource type=\"{type}\" path=\"{resPath}\" id=\"{id}\"]");
            return id;
        }

        public string AddSubResource(string type)
        {
            var id = (_subResources.Count + 1).ToString(CultureInfo.InvariantCulture);
            _subResources.Add($"[sub_resource type=\"{type}\" id=\"{id}\"]");
            return id;
        }

        public void AddNode(string name, string type, string? parent = null, IEnumerable<string>? properties = null)
        {
            var header = parent is null
                ? $"[node name=\"{name}\" type=\"{type}\"]"
                : $"[node name=\"{name}\" type=\"{type}\" parent=\"{parent}\"]";
            Append(header, properties);
        }

        public void AddInstance(string name, string parent, string extResourceId, IEnumerable<string>? properties = null)
        {
            Append($"[node name=\"{name}\" parent=\"{parent}\" instance=ExtResource(\"{extResourceId}\")]", properties);
        }

        private void Append(string header, IEnumerable<string>? properties)
        {
            var block = new StringBuilder(header);
            if (properties is not null)
            {
                foreach (var property in properties)
                {
                    block.Append('\n').Append(property);
                }
            }

            _nodes.Add(block.ToString());
        }

        public string Build()
        {
            var loadSteps = _extResources.Count + _subResources.Count + 1;
            var text = new StringBuilder();
            text.Append("[gd_scene");
            if (loadSteps > 1)
            {
                text.Append(" load_steps=").Append(loadSteps.ToString(CultureInfo.InvariantCulture));
            }

            text.Append(" format=3]\n");

            // Godot writes ext_resource entries as one contiguous group, then blank-line separated blocks.
            if (_extResources.Count > 0)
            {
                text.Append('\n');
                foreach (var extResource in _extResources)
                {
                    text.Append(extResource).Append('\n');
                }
            }

            foreach (var block in _subResources.Concat(_nodes))
            {
                text.Append('\n').Append(block).Append('\n');
            }

            return text.ToString();
        }
    }

    private static string ToPascalIdentifier(string value)
    {
        var cleaned = new StringBuilder();
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                cleaned.Append(ch);
            }
        }

        var text = cleaned.ToString();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        if (char.IsDigit(text[0]))
        {
            text = "_" + text;
        }

        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static string ToSnakeIdentifier(string value)
    {
        var pascal = ToPascalIdentifier(value);
        var text = new StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            var ch = pascal[i];
            if (char.IsUpper(ch) && i > 0 && pascal[i - 1] != '_')
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(ch));
        }

        return text.ToString();
    }

    /// <summary>
    /// Reads basic project configuration values from <c>project.godot</c>.
    /// </summary>
    /// <param name="fileService">File abstraction for project I/O.</param>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectConfigService">Project configuration service.</param>
    /// <param name="projectPath">Project directory (absolute path or path relative to the configured project root).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result containing project name and main scene fields.</returns>
    [McpServerTool(Name = "get_project_info"), Description("Retrieve basic configuration from project.godot.")]
    public static async Task<ToolResult> GetProjectInfoAsync(
        IGodotFileService fileService,
        IPathResolver pathResolver,
        IProjectConfigService projectConfigService,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        CancellationToken cancellationToken = default)
    {
        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            var defaultName = Path.GetFileName(baseDir);
            if (string.IsNullOrWhiteSpace(defaultName))
            {
                defaultName = "New Godot Project";
            }

            var created = await CreateGodotProjectAsync(fileService, pathResolver, projectPath, defaultName, cancellationToken).ConfigureAwait(false);
            if (!created.Success)
            {
                return created;
            }
        }

        var text = await File.ReadAllTextAsync(projectFile, cancellationToken).ConfigureAwait(false);
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        string name = string.Empty;
        string mainScene = string.Empty;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].Trim() == "[application]")
            {
                for (var j = i + 1; j < lines.Length; j++)
                {
                    var line = lines[j].Trim();
                    if (line.StartsWith("[", StringComparison.Ordinal))
                    {
                        break;
                    }

                    if (line.StartsWith("config/name=", StringComparison.Ordinal))
                    {
                        name = line[("config/name=".Length)..].Trim().Trim('"');
                    }

                    if (line.StartsWith("run/main_scene=", StringComparison.Ordinal))
                    {
                        mainScene = line[("run/main_scene=".Length)..].Trim().Trim('"');
                    }
                }

                break;
            }
        }

        return new ToolResult(true, "Project info loaded.", new Dictionary<string, string>
        {
            ["name"] = name,
            ["main_scene"] = mainScene
        });
    }

    /// <summary>
    /// Adds or removes an autoload singleton entry in project configuration.
    /// </summary>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectConfigService">Project configuration service.</param>
    /// <param name="projectPath">Project directory (absolute path or path relative to the configured project root).</param>
    /// <param name="key">Autoload key.</param>
    /// <param name="value">Autoload resource path.</param>
    /// <param name="enabled">Whether to add or remove the key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result describing mutation status.</returns>
    [McpServerTool(Name = "configure_autoload"), Description("Enable or disable a singleton autoload in project.godot.")]
    public static async Task<ToolResult> ConfigureAutoloadAsync(
        IPathResolver pathResolver,
        IProjectConfigService projectConfigService,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("The autoload unique key."), Required] string key,
        [Description("Script or scene path (absolute or project-relative) stored in project.godot."), Required] string value,
        [Description("Set to true to add, false to remove."), Required] bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectPath) || IsBlank(key) || IsBlank(value))
        {
            return Invalid("projectPath, key and value are required.");
        }
        try
        {
            _ = NormalizeProjectPath(pathResolver, projectPath);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }
        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            var defaultName = Path.GetFileName(baseDir);
            if (string.IsNullOrWhiteSpace(defaultName))
            {
                defaultName = "New Godot Project";
            }

            var createResult = await CreateProjectFileAtAsync(baseDir, defaultName, cancellationToken).ConfigureAwait(false);
            if (!createResult.Success)
            {
                return createResult;
            }
        }

        if (enabled)
        {
            var trimmed = value.Trim().Trim('"');
            var toolSingleton = trimmed.StartsWith("*", StringComparison.Ordinal);
            var pathPart = toolSingleton ? trimmed[1..] : trimmed;
            var godotRef = pathResolver.ToGodotResPath(pathResolver.ResolvePath(pathPart));
            var quoted = toolSingleton ? $"\"*{godotRef}\"" : $"\"{godotRef}\"";
            await SetProjectConfigValueAsync(baseDir, "autoload", key, quoted, cancellationToken).ConfigureAwait(false);
            return new ToolResult(true, $"Autoload '{key}' added.");
        }

        await RemoveProjectConfigKeyAsync(baseDir, "autoload", key, cancellationToken).ConfigureAwait(false);
        return new ToolResult(true, $"Autoload '{key}' removed.");
    }

    /// <summary>
    /// Adds a single-key input action to an empty <c>[input]</c> section (or creates the section).
    /// </summary>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectConfigService">Unused; keeps MCP DI signature consistent.</param>
    /// <param name="projectPath">Project directory.</param>
    /// <param name="actionName">Input map action name.</param>
    /// <param name="physical_key_code">Godot <c>physical_keycode</c> integer (e.g. 32 for Space).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result.</returns>
    [McpServerTool(Name = "project.add_input_action_key"), Description("Add one input map action with a physical key; only when [input] is empty or missing (avoids corrupting existing maps).")]
    public static async Task<ToolResult> AddInputActionKeyAsync(
        IPathResolver pathResolver,
        IProjectConfigService projectConfigService,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name (e.g. jump)."), Required] string actionName,
        [Description("Godot physical_keycode (see Godot @GlobalScope KEY_*)."), Required] int physical_key_code,
        CancellationToken cancellationToken = default)
    {
        _ = projectConfigService;
        if (IsBlank(projectPath) || IsBlank(actionName))
        {
            return Invalid("projectPath and actionName are required.");
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            return new ToolResult(false, "project.godot not found. Create a project first.");
        }

        var text = await File.ReadAllTextAsync(projectFile, cancellationToken).ConfigureAwait(false);
        if (!ProjectInputMapEditor.TryAppendPhysicalKeyAction(text, actionName, physical_key_code, out var updated, out var message))
        {
            return new ToolResult(false, message);
        }

        await File.WriteAllTextAsync(projectFile, updated, cancellationToken).ConfigureAwait(false);
        return new ToolResult(true, message);
    }

    [McpServerTool(Name = "project.input_list_actions"), Description("List input actions and their events from project.godot [input].")]
    public static async Task<ToolResult> ProjectInputListActionsAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        CancellationToken cancellationToken = default)
    {
        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            return new ToolResult(false, "project.godot not found. Create a project first.");
        }

        var text = await File.ReadAllTextAsync(projectFile, cancellationToken).ConfigureAwait(false);
        if (!ProjectInputMapEditor.TryListActions(text, out var actions, out var message))
        {
            return new ToolResult(false, message);
        }

        var dto = actions.Select(a => new
        {
            name = a.Name,
            deadzone = a.Deadzone,
            events = a.Events.Select(e => new
            {
                eventType = e.EventType,
                canonicalKey = e.CanonicalKey,
                serializedType = e.SerializedType,
                fields = e.SerializedFields
            }).ToList()
        }).ToList();

        return new ToolResult(true, $"Listed {dto.Count} input action(s).", dto);
    }

    [McpServerTool(Name = "project.input_add_action"), Description("Add an input action in project.godot [input].")]
    public static async Task<ToolResult> ProjectInputAddActionAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name (e.g. jump)."), Required] string actionName,
        [Description("Action deadzone value.")] double deadzone = 0.5,
        CancellationToken cancellationToken = default)
    {
        return await EditInputMapAsync(pathResolver, projectPath, cancellationToken, (string text, out string updated, out string message)
            => ProjectInputMapEditor.TryAddAction(text, actionName, deadzone, overwriteIfExists: false, out updated, out message)).ConfigureAwait(false);
    }

    [McpServerTool(Name = "project.input_update_action"), Description("Update deadzone for an existing input action.")]
    public static async Task<ToolResult> ProjectInputUpdateActionAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name (e.g. jump)."), Required] string actionName,
        [Description("Updated deadzone value.")] double deadzone,
        CancellationToken cancellationToken = default)
    {
        return await EditInputMapAsync(pathResolver, projectPath, cancellationToken, (string text, out string updated, out string message)
            => ProjectInputMapEditor.TryUpdateDeadzone(text, actionName, deadzone, out updated, out message)).ConfigureAwait(false);
    }

    [McpServerTool(Name = "project.input_remove_action"), Description("Remove an input action from project.godot [input].")]
    public static async Task<ToolResult> ProjectInputRemoveActionAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name to remove."), Required] string actionName,
        CancellationToken cancellationToken = default)
    {
        return await EditInputMapAsync(pathResolver, projectPath, cancellationToken, (string text, out string updated, out string message)
            => ProjectInputMapEditor.TryRemoveAction(text, actionName, out updated, out message)).ConfigureAwait(false);
    }

    [McpServerTool(Name = "project.input_add_event"), Description("Add an input event (key, mouse_button, joypad_button, joypad_motion) to an action.")]
    public static async Task<ToolResult> ProjectInputAddEventAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name to edit."), Required] string actionName,
        [Description("Event type: key, mouse_button, joypad_button, joypad_motion."), Required] string eventType,
        [Description("Event payload object. key: physical_key_code|key_code + modifiers; mouse_button: button_index; joypad_button: button_index; joypad_motion: axis + axis_value.")]
        Dictionary<string, JsonElement>? eventPayload = null,
        [Description("Allow duplicate events on the same action.")] bool allowDuplicate = false,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildProjectInputEvent(eventType, eventPayload, out var evt, out var error))
        {
            return Invalid(error);
        }

        return await EditInputMapAsync(pathResolver, projectPath, cancellationToken, (string text, out string updated, out string message)
            => ProjectInputMapEditor.TryAddEvent(text, actionName, evt!, allowDuplicate, out updated, out message)).ConfigureAwait(false);
    }

    [McpServerTool(Name = "project.input_remove_event"), Description("Remove an input event from an action using explicit event fields.")]
    public static async Task<ToolResult> ProjectInputRemoveEventAsync(
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Action name to edit."), Required] string actionName,
        [Description("Event type: key, mouse_button, joypad_button, joypad_motion."), Required] string eventType,
        [Description("Event payload object matching the event identity to remove.")] Dictionary<string, JsonElement>? eventPayload = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildProjectInputEvent(eventType, eventPayload, out var evt, out var error))
        {
            return Invalid(error);
        }

        return await EditInputMapAsync(pathResolver, projectPath, cancellationToken, (string text, out string updated, out string message)
            => ProjectInputMapEditor.TryRemoveEvent(text, actionName, evt!, out updated, out message)).ConfigureAwait(false);
    }

    private static bool TryBuildProjectInputEvent(
        string eventType,
        Dictionary<string, JsonElement>? payload,
        out ProjectInputEvent? inputEvent,
        out string error)
    {
        inputEvent = null;
        error = string.Empty;
        payload ??= new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var kind = eventType.Trim().ToLowerInvariant();

        bool Bool(string key, bool d = false)
            => payload.TryGetValue(key, out var j) && j.ValueKind is JsonValueKind.True or JsonValueKind.False ? j.GetBoolean() : d;

        int Int(string key, int d = 0)
            => payload.TryGetValue(key, out var j) && j.ValueKind == JsonValueKind.Number && j.TryGetInt32(out var v) ? v : d;

        double Double(string key, double d = 0)
            => payload.TryGetValue(key, out var j) && j.ValueKind == JsonValueKind.Number && j.TryGetDouble(out var v) ? v : d;

        switch (kind)
        {
            case "key":
                inputEvent = ProjectInputEvent.Key(
                    physicalKeyCode: Int("physical_key_code", 0),
                    keyCode: Int("key_code", 0),
                    shift: Bool("shift", false),
                    alt: Bool("alt", false),
                    ctrl: Bool("ctrl", false),
                    meta: Bool("meta", false));
                return true;
            case "mouse_button":
                inputEvent = ProjectInputEvent.MouseButton(Int("button_index", 1), Bool("double_click", false));
                return true;
            case "joypad_button":
                inputEvent = ProjectInputEvent.JoypadButton(Int("button_index", 0));
                return true;
            case "joypad_motion":
                inputEvent = ProjectInputEvent.JoypadMotion(Int("axis", 0), Double("axis_value", 1));
                return true;
            default:
                error = "eventType must be one of: key, mouse_button, joypad_button, joypad_motion.";
                return false;
        }
    }

    private delegate bool InputMapEditDelegate(string text, out string updated, out string message);

    private static async Task<ToolResult> EditInputMapAsync(
        IPathResolver pathResolver,
        string projectPath,
        CancellationToken cancellationToken,
        InputMapEditDelegate edit)
    {
        if (IsBlank(projectPath))
        {
            return Invalid("projectPath is required.");
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            return new ToolResult(false, "project.godot not found. Create a project first.");
        }

        var text = await File.ReadAllTextAsync(projectFile, cancellationToken).ConfigureAwait(false);
        if (!edit(text, out var updated, out var message))
        {
            return new ToolResult(false, message);
        }

        await File.WriteAllTextAsync(projectFile, updated, cancellationToken).ConfigureAwait(false);
        return new ToolResult(true, message);
    }

    /// <summary>
    /// Creates a Main-first endless runner project structure with Main scene, Level, ObstacleContainer, and optional UI scaffold.
    /// </summary>
    /// <param name="fileService">File abstraction for project I/O.</param>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectPath">Project directory (absolute path or path relative to the configured project root).</param>
    /// <param name="projectName">Project display name.</param>
    /// <param name="language">Script language ('gd' for GDScript, 'cs' for C#).</param>
    /// <param name="gameType">Game dimension ('2d' or '3d').</param>
    /// <param name="includeUi">Whether to include CanvasLayer HUD with score Label and restart Button.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result describing project creation status.</returns>
    [McpServerTool(Name = "initialize_project"), Description("Create a Main-first endless runner project structure with Main scene, Level, ObstacleContainer, and optional UI scaffold.")]
    public static async Task<ToolResult> InitializeProjectAsync(
        IGodotFileService fileService,
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("The name of the Godot project.")] string? projectName = null,
        [Description("Script language ('gd' for GDScript, 'cs' for C#). Defaults to 'gd'.")] string language = "gd",
        [Description("Game dimension ('2d' or '3d'). Defaults to '2d'.")] string gameType = "2d",
        [Description("Include CanvasLayer HUD with score Label and restart Button.")] bool includeUi = false,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectPath))
        {
            return Invalid("projectPath is required.");
        }

        var lang = language.Trim().ToLowerInvariant();
        var dim = gameType.Trim().ToLowerInvariant();
        if (lang != "gd" && lang != "cs")
        {
            return Invalid("language must be 'gd' (GDScript) or 'cs' (C#).");
        }
        if (dim != "2d" && dim != "3d")
        {
            return Invalid("gameType must be '2d' or '3d'.");
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var effectiveName = string.IsNullOrWhiteSpace(projectName) ? Path.GetFileName(baseDir) : projectName;
        if (string.IsNullOrWhiteSpace(effectiveName))
        {
            effectiveName = "New Godot Project";
        }

        var mainSceneRelativePath = "scenes/Main.tscn";
        var mainSceneResPath = "res://scenes/Main.tscn";
        var mainScriptPath = lang == "gd" ? "scripts/Main.gd" : "scripts/Main.cs";

        var projectFilePath = Path.Combine(baseDir, "project.godot");
        var existingProject = File.Exists(projectFilePath);

        Directory.CreateDirectory(Path.Combine(baseDir, "scenes"));
        Directory.CreateDirectory(Path.Combine(baseDir, "scripts"));
        Directory.CreateDirectory(Path.Combine(baseDir, "addons"));

        if (existingProject)
        {
            var text = await File.ReadAllTextAsync(projectFilePath, cancellationToken).ConfigureAwait(false);
            if (!text.Contains("run/main_scene=", StringComparison.Ordinal))
            {
                await SetProjectConfigValueAsync(baseDir, "application", "run/main_scene", $"\"{mainSceneResPath}\"", cancellationToken).ConfigureAwait(false);
            }

            // C# projects need [dotnet]/assembly_name even when project.godot already exists.
            if (lang == "cs" && !text.Contains("[dotnet]", StringComparison.Ordinal))
            {
                await SetProjectConfigValueAsync(baseDir, "dotnet", "project/assembly_name", $"\"{effectiveName}\"", cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var dotnetSection = lang == "cs" ? $"\n[dotnet]\nproject/assembly_name=\"{effectiveName}\"" : "";
            var content = $"""
                ; Engine configuration file.
                ; It's best edited using the editor UI and not directly.

                config_version=5

                [application]

                config/name="{effectiveName}"
                run/main_scene="{mainSceneResPath}"{dotnetSection}

                """;
            await File.WriteAllTextAsync(projectFilePath, content, cancellationToken).ConfigureAwait(false);
        }

        var mainScenePath = Path.Combine(baseDir, mainSceneRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var rootType = dim == "2d" ? "Node2D" : "Node3D";

        var mainScene = new TscnBuilder();
        var mainScriptId = mainScene.AddExtResource("Script", $"res://{mainScriptPath}");
        string? uiScriptId = null;
        if (includeUi)
        {
            uiScriptId = mainScene.AddExtResource("Script", lang == "gd" ? "res://scripts/UiManager.gd" : "res://scripts/UiManager.cs");
        }

        mainScene.AddNode("Main", rootType, null, new[] { $"script = ExtResource(\"{mainScriptId}\")" });
        mainScene.AddNode("Level", rootType, ".");
        mainScene.AddNode("ObstacleContainer", rootType, ".");

        if (includeUi)
        {
            mainScene.AddNode("Hud", "CanvasLayer", ".", new[] { $"script = ExtResource(\"{uiScriptId}\")" });
            mainScene.AddNode("ScoreLabel", "Label", "Hud", new[]
            {
                "offset_left = 16.0",
                "offset_top = 16.0",
                "offset_right = 216.0",
                "offset_bottom = 48.0",
                "text = \"Score: 0\""
            });
            mainScene.AddNode("RestartButton", "Button", "Hud", new[]
            {
                "offset_left = 16.0",
                "offset_top = 56.0",
                "offset_right = 136.0",
                "offset_bottom = 88.0",
                "text = \"Restart\""
            });
        }

        // Always rewrite Main scaffold + metadata so returned language/dimension matches on-disk state.
        await File.WriteAllTextAsync(mainScenePath, mainScene.Build(), cancellationToken).ConfigureAwait(false);

        var mainScriptFullPath = Path.Combine(baseDir, mainScriptPath.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllTextAsync(mainScriptFullPath, GenerateMainScript(lang, dim, includeUi), cancellationToken).ConfigureAwait(false);

        // Remove the alternate-language Main script so the project does not keep a stale companion file.
        var alternateMainScript = Path.Combine(baseDir, "scripts", lang == "gd" ? "Main.cs" : "Main.gd");
        if (File.Exists(alternateMainScript))
        {
            File.Delete(alternateMainScript);
        }

        if (includeUi)
        {
            var uiManagerPath = Path.Combine(baseDir, "scripts", lang == "gd" ? "UiManager.gd" : "UiManager.cs");
            await File.WriteAllTextAsync(uiManagerPath, GenerateUiManagerScript(lang), cancellationToken).ConfigureAwait(false);

            var alternateUiManager = Path.Combine(baseDir, "scripts", lang == "gd" ? "UiManager.cs" : "UiManager.gd");
            if (File.Exists(alternateUiManager))
            {
                File.Delete(alternateUiManager);
            }
        }

        var metaPath = Path.Combine(baseDir, ProjectMetadataFileName);
        var meta = new Dictionary<string, string>
        {
            ["language"] = lang,
            ["gameType"] = dim
        };
        await File.WriteAllTextAsync(metaPath, JsonSerializer.Serialize(meta), cancellationToken).ConfigureAwait(false);

        return new ToolResult(true, $"Project initialized: {effectiveName} ({dim}, {lang}). Main.tscn created with Level and ObstacleContainer.");
    }

    /// <summary>
    /// Creates an actor scene and optionally instantiates it into Main.tscn.
    /// </summary>
    [McpServerTool(Name = "create_actor"), Description("Create an actor scene and optionally instantiate it into Main.tscn. Supports player camera logic.")]
    public static async Task<ToolResult> CreateActorAsync(
        ISceneGraphService sceneGraphService,
        ISceneSerializer sceneSerializer,
        IGodotFileService fileService,
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Actor name (used for scene file and node name)."), Required] string actorName,
        [Description("Actor role: 'player' for player-controlled, 'enemy' for AI, 'npc' for non-player character.")] string role = "enemy",
        [Description("Script language ('gd' or 'cs'). Defaults to project metadata, then 'gd'.")] string? language = null,
        [Description("Game dimension ('2d' or '3d'). Defaults to project metadata, then '2d'.")] string? gameType = null,
        [Description("Whether to create a script for this actor.")] bool createScript = true,
        [Description("Whether to instantiate this actor into Main.tscn.")] bool addToMain = true,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectPath) || IsBlank(actorName))
        {
            return Invalid("projectPath and actorName are required.");
        }

        var (lang, dim, modeError) = await ResolveProjectModeAsync(pathResolver, projectPath, language, gameType, cancellationToken).ConfigureAwait(false);
        if (modeError is not null)
        {
            return Invalid(modeError);
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var identifier = ToPascalIdentifier(actorName);
        if (identifier.Length == 0)
        {
            return Invalid("actorName must contain at least one letter, digit or underscore.");
        }

        var actorsDir = Path.Combine(baseDir, "scenes", "actors");
        Directory.CreateDirectory(actorsDir);

        var actorScenePath = Path.Combine(actorsDir, $"{identifier}.tscn");
        var is2d = dim == "2d";
        var nodeType = is2d ? "CharacterBody2D" : "CharacterBody3D";
        var scriptExtension = lang == "gd" ? "gd" : "cs";

        var actorScene = new TscnBuilder();
        string? scriptId = null;
        if (createScript)
        {
            scriptId = actorScene.AddExtResource("Script", $"res://scenes/actors/{identifier}.{scriptExtension}");
        }

        var shapeId = actorScene.AddSubResource(is2d ? "RectangleShape2D" : "BoxShape3D");

        actorScene.AddNode(
            identifier,
            nodeType,
            null,
            createScript ? new[] { $"script = ExtResource(\"{scriptId}\")" } : null);
        actorScene.AddNode(
            is2d ? "CollisionShape2D" : "CollisionShape3D",
            is2d ? "CollisionShape2D" : "CollisionShape3D",
            ".",
            new[] { $"shape = SubResource(\"{shapeId}\")" });

        if (role == "player")
        {
            var cameraType = is2d ? "Camera2D" : "Camera3D";
            actorScene.AddNode(cameraType, cameraType, ".");
        }

        await File.WriteAllTextAsync(actorScenePath, actorScene.Build(), cancellationToken).ConfigureAwait(false);

        if (createScript)
        {
            var scriptPath = Path.Combine(actorsDir, $"{identifier}.{scriptExtension}");
            var scriptContent = GenerateActorScript(lang, dim, role, identifier);
            await File.WriteAllTextAsync(scriptPath, scriptContent, cancellationToken).ConfigureAwait(false);
        }

        if (addToMain)
        {
            var mainScenePath = Path.Combine(baseDir, "scenes", "Main.tscn");
            if (!File.Exists(mainScenePath))
            {
                return new ToolResult(false, $"Actor scene created at {actorScenePath}, but Main.tscn was not found so the actor was not registered in Main.");
            }

            var instanceResult = await InstantiatePackedSceneAsync(
                sceneGraphService,
                fileService,
                pathResolver,
                sceneSerializer,
                projectPath,
                "scenes/Main.tscn",
                "Level",
                $"scenes/actors/{identifier}.tscn",
                identifier,
                is2d ? "Node2D" : "Node3D",
                cancellationToken).ConfigureAwait(false);

            if (!instanceResult.Success)
            {
                return new ToolResult(false, $"Actor scene created at {actorScenePath}, but registering it in Main.tscn failed: {instanceResult.Message}");
            }
        }

        return new ToolResult(true, $"Actor '{identifier}' created at {actorScenePath}." + (addToMain ? " Instanced into Main.tscn/Level." : ""));
    }

    private static string GenerateActorScript(string language, string gameType, string role, string className)
    {
        var is2d = gameType == "2d";
        var baseType = is2d ? "CharacterBody2D" : "CharacterBody3D";
        var vectorZero = is2d ? "Vector2.ZERO" : "Vector3.ZERO";
        var isPlayer = role == "player";

        if (language == "gd")
        {
            var lines = new List<string>
            {
                $"extends {baseType}",
                string.Empty,
                "@export var speed: float = 300.0",
                string.Empty,
                "func _physics_process(_delta: float) -> void:"
            };

            if (isPlayer)
            {
                lines.Add(is2d
                    ? "\tvar direction := Input.get_vector(\"ui_left\", \"ui_right\", \"ui_up\", \"ui_down\")"
                    : "\tvar input := Input.get_vector(\"ui_left\", \"ui_right\", \"ui_up\", \"ui_down\")");
                lines.Add(is2d
                    ? "\tvelocity = direction * speed"
                    : "\tvelocity = Vector3(input.x, 0.0, input.y) * speed");
            }
            else
            {
                lines.Add($"\tvelocity = {vectorZero}");
            }

            lines.Add("\tmove_and_slide()");
            lines.Add(string.Empty);
            return string.Join('\n', lines);
        }

        var csharpVectorType = is2d ? "Vector2" : "Vector3";
        var body = new List<string>
        {
            "using Godot;",
            string.Empty,
            $"public partial class {className} : {baseType}",
            "{",
            "    [Export] public float Speed { get; set; } = 300.0f;",
            string.Empty,
            "    public override void _PhysicsProcess(double delta)",
            "    {"
        };

        if (isPlayer)
        {
            body.Add("        var input = Input.GetVector(\"ui_left\", \"ui_right\", \"ui_up\", \"ui_down\");");
            body.Add(is2d
                ? "        Velocity = input * Speed;"
                : "        Velocity = new Vector3(input.X, 0.0f, input.Y) * Speed;");
        }
        else
        {
            body.Add($"        Velocity = {csharpVectorType}.Zero;");
        }

        body.Add("        MoveAndSlide();");
        body.Add("    }");
        body.Add("}");
        body.Add(string.Empty);

        return string.Join('\n', body);
    }

    /// <summary>
    /// Resolves script language and game dimension, preferring explicit arguments over stored project defaults.
    /// </summary>
    private static async Task<(string lang, string dim, string? error)> ResolveProjectModeAsync(
        IPathResolver pathResolver,
        string projectPath,
        string? explicitLang,
        string? explicitDim,
        CancellationToken cancellationToken)
    {
        string? metaLang = null;
        string? metaDim = null;

        try
        {
            var baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var metaPath = Path.Combine(baseDir, ProjectMetadataFileName);
            if (File.Exists(metaPath))
            {
                var content = await File.ReadAllTextAsync(metaPath, cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(content);
                var root = doc.RootElement;
                metaLang = root.TryGetProperty("language", out var l) ? l.GetString() : null;
                metaDim = root.TryGetProperty("gameType", out var d) ? d.GetString() : null;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Missing or unreadable metadata falls back to defaults below.
        }

        var lang = Normalize(explicitLang) ?? Normalize(metaLang) ?? "gd";
        var dim = Normalize(explicitDim) ?? Normalize(metaDim) ?? "2d";

        if (lang != "gd" && lang != "cs")
        {
            return (lang, dim, "language must be 'gd' (GDScript) or 'cs' (C#).");
        }

        if (dim != "2d" && dim != "3d")
        {
            return (lang, dim, "gameType must be '2d' or '3d'.");
        }

        return (lang, dim, null);

        static string? Normalize(string? value)
            => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Creates a spawnable obstacle/scene with Area2D/Area3D, collision shape, and off-screen cleanup notifier.
    /// </summary>
    [McpServerTool(Name = "create_spawnable"), Description("Create a spawnable obstacle scene with Area2D/Area3D, collision shape, and off-screen cleanup. Injects PackedScene export and signal wiring into Main script.")]
    public static async Task<ToolResult> CreateSpawnableAsync(
        IGodotFileService fileService,
        IPathResolver pathResolver,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("Spawnable name (used for scene file and export variable)."), Required] string spawnableName,
        [Description("Script language ('gd' or 'cs'). Defaults to project metadata.")] string? language = null,
        [Description("Game dimension ('2d' or '3d'). Defaults to project metadata.")] string? gameType = null,
        [Description("Whether to create a script for this spawnable.")] bool createScript = true,
        [Description("Whether to add PackedScene export and signal to Main script.")] bool wireToMain = true,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectPath) || IsBlank(spawnableName))
        {
            return Invalid("projectPath and spawnableName are required.");
        }

        var (lang, dim, modeError) = await ResolveProjectModeAsync(pathResolver, projectPath, language, gameType, cancellationToken).ConfigureAwait(false);
        if (modeError is not null)
        {
            return Invalid(modeError);
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var identifier = ToPascalIdentifier(spawnableName);
        if (identifier.Length == 0)
        {
            return Invalid("spawnableName must contain at least one letter, digit or underscore.");
        }

        var spawnablesDir = Path.Combine(baseDir, "scenes", "spawnables");
        Directory.CreateDirectory(spawnablesDir);

        var spawnableScenePath = Path.Combine(spawnablesDir, $"{identifier}.tscn");
        var is2d = dim == "2d";
        var scriptExtension = lang == "gd" ? "gd" : "cs";

        var areaType = is2d ? "Area2D" : "Area3D";
        var shapeNodeType = is2d ? "CollisionShape2D" : "CollisionShape3D";
        var shapeResourceType = is2d ? "RectangleShape2D" : "BoxShape3D";
        var notifierType = is2d ? "VisibleOnScreenNotifier2D" : "VisibleOnScreenNotifier3D";

        var spawnableScene = new TscnBuilder();
        string? scriptId = null;
        if (createScript)
        {
            scriptId = spawnableScene.AddExtResource("Script", $"res://scenes/spawnables/{identifier}.{scriptExtension}");
        }

        var shapeId = spawnableScene.AddSubResource(shapeResourceType);

        spawnableScene.AddNode(
            identifier,
            areaType,
            null,
            createScript ? new[] { $"script = ExtResource(\"{scriptId}\")" } : null);
        spawnableScene.AddNode(shapeNodeType, shapeNodeType, ".", new[] { $"shape = SubResource(\"{shapeId}\")" });
        spawnableScene.AddNode(notifierType, notifierType, ".");

        await File.WriteAllTextAsync(spawnableScenePath, spawnableScene.Build(), cancellationToken).ConfigureAwait(false);

        if (createScript)
        {
            var scriptPath = Path.Combine(spawnablesDir, $"{identifier}.{scriptExtension}");
            var scriptContent = GenerateSpawnableScript(lang, dim, identifier);
            await File.WriteAllTextAsync(scriptPath, scriptContent, cancellationToken).ConfigureAwait(false);
        }

        var wired = false;
        if (wireToMain)
        {
            var mainScriptPath = Path.Combine(baseDir, "scripts", $"Main.{scriptExtension}");
            if (File.Exists(mainScriptPath))
            {
                var mainContent = await File.ReadAllTextAsync(mainScriptPath, cancellationToken).ConfigureAwait(false);
                var updated = InjectSpawnableExport(mainContent, lang, identifier);
                if (updated is not null)
                {
                    await File.WriteAllTextAsync(mainScriptPath, updated, cancellationToken).ConfigureAwait(false);
                    wired = true;
                }
            }
        }

        return new ToolResult(true, $"Spawnable '{identifier}' created at {spawnableScenePath}." + (wired ? " PackedScene export added to Main script." : ""));
    }

    /// <summary>
    /// Inserts a PackedScene export for a spawnable into the main script, returning <c>null</c> when already present.
    /// </summary>
    private static string? InjectSpawnableExport(string mainScript, string language, string identifier)
    {
        var normalized = mainScript.Replace("\r\n", "\n");

        if (language == "gd")
        {
            var exportLine = $"@export var {ToSnakeIdentifier(identifier)}_scene: PackedScene";
            if (normalized.Contains(exportLine, StringComparison.Ordinal))
            {
                return null;
            }

            var extendsIndex = normalized.IndexOf("extends ", StringComparison.Ordinal);
            if (extendsIndex < 0)
            {
                return null;
            }

            var lineEnd = normalized.IndexOf('\n', extendsIndex);
            if (lineEnd < 0)
            {
                return normalized + "\n\n" + exportLine + "\n";
            }

            return normalized.Insert(lineEnd + 1, "\n" + exportLine + "\n");
        }

        var property = $"[Export] public PackedScene {identifier}Scene {{ get; set; }}";
        if (normalized.Contains($"PackedScene {identifier}Scene", StringComparison.Ordinal))
        {
            return null;
        }

        var classIndex = normalized.IndexOf("public partial class", StringComparison.Ordinal);
        if (classIndex < 0)
        {
            return null;
        }

        var braceIndex = normalized.IndexOf('{', classIndex);
        if (braceIndex < 0)
        {
            return null;
        }

        var afterBrace = normalized.IndexOf('\n', braceIndex);
        if (afterBrace < 0)
        {
            return null;
        }

        return normalized.Insert(afterBrace + 1, "    " + property + "\n\n");
    }

    private static string GenerateSpawnableScript(string language, string gameType, string className)
    {
        var is2d = gameType == "2d";
        var baseType = is2d ? "Area2D" : "Area3D";
        var notifierType = is2d ? "VisibleOnScreenNotifier2D" : "VisibleOnScreenNotifier3D";

        if (language == "gd")
        {
            return string.Join('\n',
                $"extends {baseType}",
                string.Empty,
                "func _ready() -> void:",
                $"\t${notifierType}.screen_exited.connect(_on_screen_exited)",
                string.Empty,
                "func _on_screen_exited() -> void:",
                "\tqueue_free()",
                string.Empty);
        }

        return string.Join('\n',
            "using Godot;",
            string.Empty,
            $"public partial class {className} : {baseType}",
            "{",
            "    public override void _Ready()",
            "    {",
            $"        GetNode<{notifierType}>(\"{notifierType}\").ScreenExited += OnScreenExited;",
            "    }",
            string.Empty,
            "    private void OnScreenExited()",
            "    {",
            "        QueueFree();",
            "    }",
            "}",
            string.Empty);
    }

    private static string GenerateMainScript(string language, string gameType, bool includeUi)
    {
        var is2d = gameType == "2d";
        var rootType = is2d ? "Node2D" : "Node3D";

        if (language == "gd")
        {
            var lines = new List<string>
            {
                $"extends {rootType}",
                string.Empty,
                "var score: int = 0",
                string.Empty,
                $"@onready var level: {rootType} = $Level",
                $"@onready var obstacle_container: {rootType} = $ObstacleContainer"
            };

            if (includeUi)
            {
                lines.Add("@onready var hud: CanvasLayer = $Hud");
                lines.Add(string.Empty);
                lines.Add("func _ready() -> void:");
                lines.Add("\tset_score(0)");
            }

            lines.Add(string.Empty);
            lines.Add("func add_spawnable(spawnable_scene: PackedScene) -> Node:");
            lines.Add("\tvar instance := spawnable_scene.instantiate()");
            lines.Add("\tobstacle_container.add_child(instance)");
            lines.Add("\treturn instance");
            lines.Add(string.Empty);
            lines.Add("func set_score(value: int) -> void:");
            lines.Add("\tscore = value");
            if (includeUi)
            {
                lines.Add("\thud.update_score(score)");
            }

            lines.Add(string.Empty);
            return string.Join('\n', lines);
        }

        var body = new List<string>
        {
            "using Godot;",
            string.Empty,
            $"public partial class Main : {rootType}",
            "{",
            "    private int _score;",
            string.Empty,
            $"    public {rootType} Level {{ get; private set; }}",
            string.Empty,
            $"    public {rootType} ObstacleContainer {{ get; private set; }}",
            string.Empty
        };

        if (includeUi)
        {
            body.Add("    private UiManager _hud;");
            body.Add(string.Empty);
        }

        body.Add("    public override void _Ready()");
        body.Add("    {");
        body.Add($"        Level = GetNode<{rootType}>(\"Level\");");
        body.Add($"        ObstacleContainer = GetNode<{rootType}>(\"ObstacleContainer\");");
        if (includeUi)
        {
            body.Add("        _hud = GetNode<UiManager>(\"Hud\");");
            body.Add("        SetScore(0);");
        }

        body.Add("    }");
        body.Add(string.Empty);
        body.Add("    public Node AddSpawnable(PackedScene spawnableScene)");
        body.Add("    {");
        body.Add("        var instance = spawnableScene.Instantiate();");
        body.Add("        ObstacleContainer.AddChild(instance);");
        body.Add("        return instance;");
        body.Add("    }");
        body.Add(string.Empty);
        body.Add("    public void SetScore(int value)");
        body.Add("    {");
        body.Add("        _score = value;");
        if (includeUi)
        {
            body.Add("        _hud?.UpdateScore(_score);");
        }

        body.Add("    }");
        body.Add("}");
        body.Add(string.Empty);

        return string.Join('\n', body);
    }

    private static string GenerateUiManagerScript(string language)
    {
        if (language == "gd")
        {
            return string.Join('\n',
                "extends CanvasLayer",
                string.Empty,
                "@onready var score_label: Label = $ScoreLabel",
                "@onready var restart_button: Button = $RestartButton",
                string.Empty,
                "func _ready() -> void:",
                "\trestart_button.pressed.connect(_on_restart_pressed)",
                string.Empty,
                "func update_score(value: int) -> void:",
                "\tscore_label.text = \"Score: %d\" % value",
                string.Empty,
                "func _on_restart_pressed() -> void:",
                "\tget_tree().reload_current_scene()",
                string.Empty);
        }

        return string.Join('\n',
            "using Godot;",
            string.Empty,
            "public partial class UiManager : CanvasLayer",
            "{",
            "    private Label _scoreLabel;",
            "    private Button _restartButton;",
            string.Empty,
            "    public override void _Ready()",
            "    {",
            "        _scoreLabel = GetNode<Label>(\"ScoreLabel\");",
            "        _restartButton = GetNode<Button>(\"RestartButton\");",
            "        _restartButton.Pressed += OnRestartPressed;",
            "    }",
            string.Empty,
            "    public void UpdateScore(int value)",
            "    {",
            "        _scoreLabel.Text = $\"Score: {value}\";",
            "    }",
            string.Empty,
            "    private void OnRestartPressed()",
            "    {",
            "        GetTree().ReloadCurrentScene();",
            "    }",
            "}",
            string.Empty);
    }

    /// <summary>
    /// Enables an editor plugin entry in project configuration.
    /// </summary>
    /// <param name="pathResolver">Path resolver for project paths.</param>
    /// <param name="projectConfigService">Project configuration service.</param>
    /// <param name="projectPath">Project directory (absolute path or path relative to the configured project root).</param>
    /// <param name="pluginName">Plugin folder name under the <c>addons</c> directory.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Tool result describing plugin enablement status.</returns>
    [McpServerTool(Name = "add_plugin"), Description("Register an editor plugin in project.godot.")]
    public static async Task<ToolResult> AddPluginAsync(
        IPathResolver pathResolver,
        IProjectConfigService projectConfigService,
        [Description("Project directory (absolute path or path relative to the configured project root)."), Required] string projectPath,
        [Description("The folder name of the plugin under addons/."), Required] string pluginName,
        CancellationToken cancellationToken = default)
    {
        if (IsBlank(projectPath) || IsBlank(pluginName))
        {
            return Invalid("projectPath and pluginName are required.");
        }
        try
        {
            _ = NormalizeProjectPath(pathResolver, projectPath);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        string baseDir;
        try
        {
            baseDir = NormalizeProjectPath(pathResolver, projectPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (InvalidOperationException ex)
        {
            return Invalid(ex.Message);
        }

        var projectFile = Path.Combine(baseDir, "project.godot");
        if (!File.Exists(projectFile))
        {
            var defaultName = Path.GetFileName(baseDir);
            if (string.IsNullOrWhiteSpace(defaultName))
            {
                defaultName = "New Godot Project";
            }

            var createResult = await CreateProjectFileAtAsync(baseDir, defaultName, cancellationToken).ConfigureAwait(false);
            if (!createResult.Success)
            {
                return createResult;
            }
        }

        await SetProjectConfigValueAsync(baseDir, "editor_plugins", pluginName, "true", cancellationToken).ConfigureAwait(false);
        return new ToolResult(true, $"Plugin '{pluginName}' enabled in project config.");
    }
}
