using System;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Shared world book of a group (Android: GroupStorage.getGroupsForCharacter /
    /// appendWorldBookEntry / saveWorldBook). The book is plain text, one dated lore line per
    /// entry, stored on the Group itself and injected into prompts as "[Shared World Book]".
    /// </summary>
    public static class GroupWorldBookService
    {
        /// <summary>
        /// First group that has this character as a member, or null. Member lists hold avatar
        /// file names; both "name" and "name.png" spellings are accepted.
        /// </summary>
        public static async Task<Group> GetGroupForCharacterAsync(string characterFileName)
        {
            if (string.IsNullOrWhiteSpace(characterFileName)) return null;
            try
            {
                var wanted = Normalize(characterFileName);
                var groups = await App.Groups.GetAllGroupsAsync();
                return groups.FirstOrDefault(g =>
                    g?.Members != null && g.Members.Any(m => Normalize(m) == wanted));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Append a dated lore entry ("[yyyy-MM-dd] entry") to the group's world book and persist.
        /// Returns the updated world book text, or null if the group no longer exists.
        /// </summary>
        public static async Task<string> AppendEntryAsync(string groupId, string entry)
        {
            if (string.IsNullOrWhiteSpace(groupId) || string.IsNullOrWhiteSpace(entry)) return null;
            var group = App.Groups.GetGroup(groupId);
            if (group == null) return null;

            var line = "[" + DateTime.Now.ToString("yyyy-MM-dd") + "] " + entry.Trim();
            var current = group.WorldBook ?? "";
            group.WorldBook = string.IsNullOrWhiteSpace(current) ? line : current + "\n" + line;
            await App.Groups.SaveGroupAsync(group);
            return group.WorldBook;
        }

        /// <summary>Overwrite the world book entirely (editor UI). Returns false if the group is gone.</summary>
        public static async Task<bool> SaveAsync(string groupId, string content)
        {
            if (string.IsNullOrWhiteSpace(groupId)) return false;
            var group = App.Groups.GetGroup(groupId);
            if (group == null) return false;
            group.WorldBook = content ?? "";
            await App.Groups.SaveGroupAsync(group);
            return true;
        }

        private static string Normalize(string fileName)
        {
            var s = (fileName ?? "").Trim();
            if (s.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                s = s.Substring(0, s.Length - 4);
            return s.ToLowerInvariant();
        }
    }
}
