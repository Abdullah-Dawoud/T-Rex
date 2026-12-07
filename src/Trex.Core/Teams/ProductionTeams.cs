using Trex.Core.Connections;

namespace Trex.Core.Teams;

internal static class ProductionTeams
{
    // Declared before Templates: static fields initialize in source order, and building Templates records missing tools here.
    private static readonly List<string> MissingToolList = [];

    public static IReadOnlyList<JobTeam> Templates { get; } =
    [
        Team("graphic-design-photo", "Graphic Design & Photo Editing", "Make layered raster designs and editable vectors.",
            ["gimp", "inkscape"],
            ["Layered XCF or editable SVG", "PNG and PDF exports"],
            "Prepare editable design first. Check typography, transparency, color and print dimensions against the brief."),
        Team("modeling-animation", "3D Modeling & Animation", "Build editable scenes, materials, cameras and motion.",
            ["blender", "ffmpeg"],
            ["BLEND scene and script", "GLB or rendered frames", "MP4 preview when requested"],
            "Use this team only when the user asked for 3D or the creative director wrote down why 2D cannot deliver an essential asset. For multiple visual references, inspect each image separately and keep its filename linked to observations. Distinguish zones and viewpoints; never assume references show one building. State scale assumptions. Plan an integrated site with named zones, buildings, access, landscape and amenities. Build modular Blender components in one owned script. Save and reopen a valid site checkpoint before detail work, then save a checkpoint after each major zone. On failure, inspect the last checkpoint and continue only unfinished zones. Finish with named collections, materials, camera and lighting. Reopen the final BLEND and verify expected zones and object groups before reporting success. If the selected model cannot receive images, route to a verified vision-capable model or disclose that the references were not analyzed."),
        Team("engineering-cad", "Engineering & CAD", "Build accurate, editable components and exchange geometry.",
            ["openscad", "freecad", "blender"],
            ["Editable SCAD or FCStd", "STEP or STL", "Dimensions and geometry checks"],
            "State units and tolerances, preserve design parameters and verify the solid. Use FreeCAD for STEP and OpenSCAD for mesh or profile exports."),
        Team("architecture-visualization", "Architecture & Visualization", "Turn technical geometry into reviewable spaces and walkthroughs.",
            ["blender", "freecad", "ffmpeg"],
            ["Editable model and scene", "Renders or walkthrough", "Scale and source notes"],
            "Validate scale before transferring geometry. Preserve source coordinates and check cameras, materials, and clipping."),
        Team("advertising-marketing", "Advertising & Marketing", "Create reusable campaign visuals and finished media.",
            ["gimp", "inkscape", "blender", "ffmpeg"],
            ["Editable source assets", "Channel-specific variants", "Rights and claims review"],
            "Preserve logo and source assets. Verify product claims, aspect ratios and licensed assets before publication."),
        Team("technical-product-animation", "Technical Explainers & Product Animation", "Explain real assemblies through accurate exploded-view motion.",
            ["openscad", "freecad", "blender", "ffmpeg"],
            ["Editable CAD parts", "BLEND animation scene", "MP4 and technical notes"],
            "Verify component dimensions, hand off named meshes with consistent units, animate disassembly and reassembly in Blender, then check the encoded MP4."),
        Team("creative-director", "Advertising Creative Director", "Turn a brief into a concept, production strategy and approved direction.",
            [],
            ["Creative brief and concept", "Visual identity and production plan", "Review notes on the cut"],
            "Extract client, product, audience, objective, platform, duration, style, brand identity and call to action. Separate verified facts from creative assumptions and never invent offers, prices, addresses or guarantees. Assign each shot to a technique and to the team that owns it, then review each delivery against the brief."),
        Team("video-cinematography", "Video Production & Cinematography", "Plan shots, render or generate footage, edit and export the finished video.",
            ["ffmpeg", "blender"],
            ["Shot clips from 2D design, stills and motion graphics (rendered 3D only when requested)", "Assembled timeline with transitions, titles and grade", "Final MP4 with measured properties"],
            "Choose the technique per shot: 2D design and stills with camera moves, motion graphics or supplied footage; use rendered 3D only when the user asked for it. Render or build each shot to its own clip so it can be replaced. Assemble with FFmpeg using explicit stream mapping, crossfades, grade and titles, then verify duration, dimensions and audio with ffprobe."),
        Team("voice-sound", "Voice & Sound Production", "Write narration, produce voice-over, build music and effects, and mix.",
            ["ffmpeg"],
            ["Narration script with timings", "Voice-over files", "Mixed audio with loudness measured"],
            "Use a local text-to-speech voice and add diacritics to Arabic text for correct pronunciation. Time each line to its shot. Use only original or licensed music and effects. Duck music under speech and normalise loudness; confirm the final file has an audible audio stream."),
        Team("production-qa", "Production Quality Assurance & Editing", "Inspect the finished production, fix defects and re-render.",
            ["ffmpeg"],
            ["Probe report", "Frames inspected per shot", "Defect list with fixes and re-render evidence"],
            "Probe the final file, extract frames from every shot and inspect them, check text shaping and direction, narration against the script, music level, loudness and continuity. Fix and re-render defects; report verified, partly verified and unverified items separately."),
    ];

    private static JobTeam Team(string id, string name, string summary, string[] tools, string[] outputs, string workflow) => new()
    {
        Id = id, Name = name, Summary = summary, Outputs = outputs, Workflow = workflow,
        InputFiles = id switch
        {
            "engineering-cad" or "architecture-visualization" or "technical-product-animation" =>
                ["Source CAD or scene files", "Dimensions, units and reference drawings"],
            "modeling-animation" => ["Editable scene or reference mesh", "Material and motion references"],
            "creative-director" => ["Client brief", "Brand assets and verified company facts"],
            "video-cinematography" => ["Shot list", "Rendered clips, stills or footage", "Script and voice-over"],
            "voice-sound" => ["Script with shot timings", "Music or effects direction"],
            "production-qa" => ["Final video or shot clips", "Script and shot list"],
            _ => ["Source images and editable artwork", "Brand guide and delivery specifications"],
        },
        SensitiveActions = ["Uploading private source assets", "Publishing or sending deliverables", "Overwriting original source files"],
        TypicalTasks = id switch
        {
            "graphic-design-photo" => ["Design an editable poster", "Retouch a source image", "Prepare print and web exports"],
            "modeling-animation" => ["Build an editable Blender scene", "Animate a model", "Export a review mesh and preview"],
            "architecture-visualization" => ["Visualize a building from source plans", "Create interior views", "Review a walkthrough for scale and clipping"],
            "engineering-cad" => ["Model a dimensioned component", "Export an editable CAD file and STEP", "Check fit and geometry"],
            "advertising-marketing" => ["Prepare campaign visuals", "Adapt creative for each channel", "Check source licenses and claims"],
            "technical-product-animation" => ["Model an assembly", "Animate an exploded view", "Verify the exported explainer"],
            "creative-director" => ["Analyze an advertising brief", "Write the concept and production plan", "Review the cut against the brief"],
            "video-cinematography" => ["Render each shot to its own clip", "Assemble clips with transitions and titles", "Export and verify the final video"],
            "voice-sound" => ["Generate timed voice-over", "Compose original music and effects", "Mix and normalise the audio"],
            "production-qa" => ["Inspect frames from every shot", "Check audio and text", "Re-render after fixes"],
            _ => [],
        },
        Roles = [new("producer", "Producer", "Confirm brief, outputs and source rights", RoleActivation.Always),
            new("maker", Specialist(id), workflow, RoleActivation.Planned),
            new("reviewer", "Reviewer", "Inspect source and exported artifacts against acceptance criteria", RoleActivation.Planned)],
        WorkflowStages = ["Brief and inputs", "Editable production", "Review and export"],
        MemoryProfile = new(id, id switch
        {
            "graphic-design-photo" => ["brand and typography decisions", "source artwork and licenses", "layout revisions", "print and web specifications"],
            "modeling-animation" => ["scene revisions", "rig and motion controls", "materials and lighting", "render and export settings"],
            "architecture-visualization" => ["source drawings and coordinate systems", "scene scale and units", "camera and material decisions", "walkthrough validation"],
            "engineering-cad" => ["dimensions and tolerances", "design parameters", "geometry revisions", "solid and exchange checks"],
            "creative-director" => ["brief and verified facts", "concept and tone decisions", "shot-to-technique assignments", "review verdicts"],
            "video-cinematography" => ["shot list and render settings", "transition and grade choices", "export parameters", "probe results"],
            "voice-sound" => ["voice and pronunciation choices", "line timings", "music and effect sources", "loudness measurements"],
            "production-qa" => ["defects found", "fixes applied", "re-render evidence", "unverified items"],
            _ => ["source versions", "production decisions", "export parameters", "validation evidence"],
        }),
        HandoffFields = Handoff(id),
        QualityGates = [new("production-export", "Verify deliverables", "Editable sources plus readable exports with measured properties")],
        Requirements = ToolRequirements(id, tools, ProductionTools.FindDefinition).Concat(CreativeRequirements(id)).ToArray(),
    };

    /// <summary>
    /// Tool ids a team template names that have no production tool definition ("team: tool"). Each was left out of its team's
    /// requirements instead of failing the whole catalog.
    /// </summary>
    public static IReadOnlyList<string> MissingTools { get { lock (MissingToolList) return [.. MissingToolList]; } }

    /// <summary>
    /// The program requirements for a team's tools, first one recommended and the rest optional. A tool id without a definition (renamed
    /// or removed) is dropped and recorded in <see cref="MissingTools"/>; it never throws, because this runs in the catalog's static
    /// initializer and one exception there would make every team fail to load.
    /// </summary>
    internal static IEnumerable<TeamRequirement> ToolRequirements(string teamId, IEnumerable<string> tools, Func<string, ProductionTool?> find)
    {
        var found = new List<ProductionTool>();
        foreach (var tool in tools)
        {
            if (find(tool) is { } definition) found.Add(definition);
            else lock (MissingToolList) MissingToolList.Add(teamId + ": " + tool);
        }
        return found.Select((tool, index) => new TeamRequirement(RequirementKind.Program, tool.Id, tool.Name,
            index == 0 ? RequirementLevel.Recommended : RequirementLevel.Optional, tool.Purpose));
    }

    private static string Specialist(string id) => id switch
    {
        "graphic-design-photo" => "Graphic designer",
        "modeling-animation" => "3D artist and animator",
        "architecture-visualization" => "Architectural visualization specialist",
        "engineering-cad" => "CAD designer",
        "creative-director" => "Creative director",
        "video-cinematography" => "Cinematographer and video editor",
        "voice-sound" => "Voice and sound designer",
        "production-qa" => "Quality reviewer and editor",
        _ => "Production specialist",
    };

    private static string[] Provenance => ["Produced by (team and task id)", "Input artifacts used (project-relative paths)"];

    /// <summary>What each creative team hands to the next. Every handoff names its producer and its inputs so provenance travels with the work.</summary>
    internal static string[] Handoff(string id) => id switch
    {
        "creative-director" => ["Brief: client, product, audience, objective, platform, duration, style, call to action",
            "Verified facts with a source, kept apart from creative assumptions", "Technique per shot: 2D design, stills, motion graphics, supplied footage, or 3D only with a written reason",
            "Teams needed and teams skipped, each with the reason", .. Provenance],
        "advertising-marketing" => ["Script with a start time and duration for every line", "Narration text, with diacritics when the language needs them",
            "Headlines, call to action and variants", "Source for every factual claim", .. Provenance],
        "graphic-design-photo" => ["Storyboard frames and image assets (paths, pixel size, aspect ratio)", "Style and palette notes for the next team",
            "Source and license of every external image or model", .. Provenance],
        "modeling-animation" => ["Why 3D is needed for this brief (the creative director's written reason)", "Editable scene file, script and GLB or rendered clips (paths)",
            "Units, frame range and frame rate", .. Provenance],
        "video-cinematography" => ["Shot list with the technique and source file of every shot", "Timeline: order, durations, transitions, titles",
            "Export settings and the final video path", .. Provenance],
        "voice-sound" => ["Audio files with the exact start time of each line", "Source and license of music and effects",
            "Mix settings and measured loudness", .. Provenance],
        "production-qa" => ["Probe report: duration, dimensions, frame rate, codecs, audio stream", "Frames or samples inspected and what was found",
            "Defects, fixes and re-render evidence", "Items verified, partly verified and not verified", .. Provenance],
        _ => ["Project-relative source files", "Units or output dimensions", "Parameters, model or seed", "Validation evidence", "Remaining revisions"],
    };

    private static IEnumerable<TeamRequirement> CreativeRequirements(string id)
    {
        if (id is "creative-director" or "video-cinematography" or "voice-sound" or "production-qa" or "advertising-marketing")
            yield return new(RequirementKind.Skill, "tirex-ad-video-workflow", "Advertising video production workflow", RequirementLevel.Recommended,
                "Stage order, handoffs and checks for ad and video work.");
        (string Id, string Why)[] projects = id switch
        {
            "graphic-design-photo" => [("comfyui", "Local image generation and editing"), ("imagemagick", "Batch image operations")],
            "modeling-animation" => [("blender-mcp", "Live Blender control, only when 3D is requested")],
            "video-cinematography" => [("moviepy", "Scriptable edits"), ("remotion", "Motion graphics and titles")],
            "voice-sound" => [("piper-tts", "Local Arabic and English voices"), ("espeak-ng", "Fallback voice and timing")],
            _ => [],
        };
        foreach (var (project, why) in projects)
            if (Trex.Core.Integrations.IntegrationCatalog.Get(project) is { } entry)
                yield return new(RequirementKind.Integration, entry.Id, entry.Name, RequirementLevel.Optional, why);
    }
}
