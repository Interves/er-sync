namespace Berry;

// A null file denotes a section header. A null group denotes a flat file row.
internal sealed record GroupListItem(string? Group, Row? File, int Count = 0, bool Folded = false);

internal static class GroupSections
{
    internal static GroupListItem[] Build(Row[] matches, Row[] all, Organizer settings,
        bool groupList, bool narrowed, bool searching, HashSet<string> folded)
    {
        var groups = groupList ? settings.Groups(all) : [];
        if (groups.Length == 0) return matches.Select(row => new GroupListItem(null, row)).ToArray();

        var byGroup = matches.ToLookup(row => settings.Group(row.Id));
        var result = new List<GroupListItem>();
        foreach (string group in groups.Append(""))
        {
            var files = byGroup[group];
            int count = files.Count();
            if (count == 0 && (narrowed || group == "")) continue;
            bool closed = !searching && folded.Contains(group);
            result.Add(new(group, null, count, closed));
            if (!closed) result.AddRange(files.Select(row => new GroupListItem(group, row)));
        }
        return result.ToArray();
    }
}
