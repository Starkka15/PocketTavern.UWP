using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.ViewModels
{
    public class GroupsViewModel : ViewModelBase
    {
        public ObservableCollection<Group> Groups { get; } = new ObservableCollection<Group>();
        public ObservableCollection<Character> AllCharacters { get; } = new ObservableCollection<Character>();

        private string _error;
        public string Error { get => _error; set => Set(ref _error, value); }

        private bool _isLoading;
        public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }

        public async Task LoadAsync()
        {
            IsLoading = true;
            try
            {
                var groups = await App.Groups.GetAllGroupsAsync();
                Groups.Clear();
                foreach (var g in groups) Groups.Add(g);

                var chars = await App.Characters.GetAllCharactersAsync();
                AllCharacters.Clear();
                foreach (var c in chars) AllCharacters.Add(c);
            }
            catch (Exception ex)
            {
                Error = ex.Message;
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>
        /// Create a group from character file names. Returns null and sets <see cref="Error"/>
        /// when the name is blank or fewer than two members are chosen.
        /// </summary>
        public Group CreateGroup(string name, List<string> memberAvatars)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                Error = "Group name cannot be empty";
                return null;
            }
            if (memberAvatars == null || memberAvatars.Count < 2)
            {
                Error = "Select at least 2 characters";
                return null;
            }
            try
            {
                var group = App.Groups.CreateGroup(name.Trim(), memberAvatars);
                Groups.Add(group);
                return group;
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                return null;
            }
        }

        /// <summary>Delete the group and its chats.</summary>
        public void DeleteGroup(Group group)
        {
            if (group == null) return;
            App.Groups.DeleteGroup(group.Id);
            Groups.Remove(group);
        }

        public string MemberSummary(Group group)
        {
            int count = group?.Members?.Count ?? 0;
            return count + " members";
        }

        /// <summary>Character for a member key, with or without a ".png" ending. Null when it is gone.</summary>
        public Character FindMember(string member)
        {
            if (string.IsNullOrEmpty(member)) return null;
            var key = Data.GroupStorage.WithoutPng(member);
            return AllCharacters.FirstOrDefault(c =>
                string.Equals(c.Avatar, key, StringComparison.OrdinalIgnoreCase));
        }

        public void ClearError() => Error = null;
    }
}
