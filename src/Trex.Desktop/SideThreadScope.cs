namespace Trex.Desktop;

/// <summary>What a side thread shares with the chat it was opened from: the chat's first session id and its folder profile.</summary>
public sealed record SideThreadScope(string ParentRootId, Trex.Core.Settings.ProjectProfile? Project);
