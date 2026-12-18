using Sample.Hosted.Pages.Shared.Models;

namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class LayoutOptions
    {
        public static MainContentLayoutOptions Full(string title) => new() { Title = title };

        public static MainContentLayoutOptions Article(string title) =>
            new()
            {
                Title = title,
                CenterHorizontally = true,
                GridTier = BootstrapGridTier.Lg,
                ColumnSize = BootstrapColumnSize.Eight
            };

        public static MainContentLayoutOptions Centered(string title) =>
            new()
            {
                Title = title,
                CenterVertically = true,
                CenterHorizontally = true,
                ColumnSize = BootstrapColumnSize.Six,
                TextAlignment = BootstrapTextAlignment.TextCenter
            };
    }
}
