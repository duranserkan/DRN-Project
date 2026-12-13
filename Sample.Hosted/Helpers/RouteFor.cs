namespace Sample.Hosted.Helpers;

public static partial class Get
{
    public static partial class Route
    {
        public const string ApiPrefix = "/Api";
        public const string Diagnostics = $"{ApiPrefix}/Diagnostics/[controller]";
        public const string QA = $"{ApiPrefix}/QA/[controller]";
        public const string Sample = $"{ApiPrefix}/Sample/[controller]";
        public const string User = $"{ApiPrefix}/User/[controller]";
    }
}
