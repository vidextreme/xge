// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

namespace xgEditor.CoreCLR
{
    // The selected profiles, for controls that show what they have in common and edit them all.
    internal sealed class ProfileSelection
    {
        public ProfileSelection(BuildProfileStore.Entry primary, IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            Primary = primary;
            Entries = entries;
            Key = string.Join('|', entries.Select(e => e.Profile.Guid));
        }

        // The one selected last. Its values show where all have the same.
        public BuildProfileStore.Entry Primary { get; }
        public IReadOnlyList<BuildProfileStore.Entry> Entries { get; }
        public BuildProfile Profile => Primary.Profile;
        public IEnumerable<BuildProfile> Profiles => Entries.Select(e => e.Profile);
        public bool Many => Entries.Count > 1;
        // The same for the same profiles.
        public string Key { get; }

        public bool Mixed<T>(Func<BuildProfile, T> value) => Profiles.Select(value).Distinct().Skip(1).Any();

        // Whether something is true for all of them, for none, or (null) for some.
        public bool? Share(Func<BuildProfile, bool> value)
        {
            int count = Profiles.Count(value);
            return count == Entries.Count ? true : count == 0 ? false : null;
        }

        public void Each(Action<BuildProfile> edit)
        {
            foreach (BuildProfile profile in Profiles)
                edit(profile);
        }
    }
}
