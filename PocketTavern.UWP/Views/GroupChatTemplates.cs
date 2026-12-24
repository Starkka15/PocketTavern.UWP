using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Views
{
    /// <summary>
    /// Picks the bubble layout of a group chat message, the way Android's GroupChatScreen does:
    /// narrator text gets the centered narrator card, everything else (character replies and
    /// scene images) the avatar bubble, user messages the right-aligned bubble.
    /// </summary>
    public sealed class GroupMessageTemplateSelector : DataTemplateSelector
    {
        public DataTemplate NarratorTemplate { get; set; }
        public DataTemplate CharacterTemplate { get; set; }
        public DataTemplate UserTemplate { get; set; }

        protected override DataTemplate SelectTemplateCore(object item)
        {
            return Pick(item) ?? base.SelectTemplateCore(item);
        }

        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
        {
            return Pick(item) ?? base.SelectTemplateCore(item, container);
        }

        private DataTemplate Pick(object item)
        {
            if (!(item is ChatMessage msg)) return null;
            if (msg.IsUser) return UserTemplate;
            if (msg.IsNarrator && !msg.HasImage) return NarratorTemplate;
            return CharacterTemplate;
        }
    }

    /// <summary>Image sources for the group chat page, built from ms-appdata URIs.</summary>
    public static class GroupChatImages
    {
        /// <summary>URI of a character avatar in LocalFolder, or null when there is no such file.</summary>
        public static Uri AvatarUri(string avatar)
        {
            if (string.IsNullOrWhiteSpace(avatar)) return null;
            try
            {
                if (!App.Characters.AvatarExists(avatar)) return null;
                return new Uri("ms-appdata:///local/characters/avatars/" + EscapeSegment(avatar) + ".png");
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>URI of a file given by its path relative to LocalFolder, or null when missing.</summary>
        public static Uri LocalFileUri(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            try
            {
                var full = Path.Combine(ApplicationData.Current.LocalFolder.Path, relativePath);
                if (!File.Exists(full)) return null;
                var segments = relativePath.Replace('\\', '/')
                    .Split('/')
                    .Where(s => s.Length > 0)
                    .Select(EscapeSegment);
                return new Uri("ms-appdata:///local/" + string.Join("/", segments));
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static ImageSource AvatarSource(string avatar, int decodePixelWidth)
        {
            var uri = AvatarUri(avatar);
            if (uri == null) return null;
            try
            {
                var bitmap = new BitmapImage { DecodePixelWidth = decodePixelWidth };
                bitmap.UriSource = uri;
                return bitmap;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // The Uri class escapes spaces and the like itself; only these three would change the
        // meaning of the URI (escape, fragment, query).
        private static string EscapeSegment(string segment)
            => segment.Replace("%", "%25").Replace("#", "%23").Replace("?", "%3F");
    }

    /// <summary>Sender avatar file stem → small avatar bitmap (null when the member has no avatar).</summary>
    public sealed class GroupAvatarSourceConverter : IValueConverter
    {
        private readonly Dictionary<string, ImageSource> _cache = new Dictionary<string, ImageSource>();

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            var avatar = value as string;
            if (string.IsNullOrWhiteSpace(avatar)) return null;
            if (_cache.TryGetValue(avatar, out var cached)) return cached;
            var source = GroupChatImages.AvatarSource(avatar, 96);
            _cache[avatar] = source;
            return source;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
            => throw new NotImplementedException();
    }

    /// <summary>Image path relative to LocalFolder → bitmap for a scene image message.</summary>
    public sealed class GroupImageSourceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            var uri = GroupChatImages.LocalFileUri(value as string);
            if (uri == null) return null;
            try { return new BitmapImage(uri); }
            catch (Exception) { return null; }
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
            => throw new NotImplementedException();
    }
}
