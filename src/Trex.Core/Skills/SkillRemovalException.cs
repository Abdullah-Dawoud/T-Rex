namespace Trex.Core.Skills;

/// <summary>A skill could not be removed because a file in its folder is in use or protected. It stays registered.</summary>
public sealed class SkillRemovalException(string skillName, Exception inner)
    : IOException($"{skillName} was not removed: a file in its folder is in use or protected. Close any program using it and try again.", inner)
{
    public string SkillName { get; } = skillName;
}
