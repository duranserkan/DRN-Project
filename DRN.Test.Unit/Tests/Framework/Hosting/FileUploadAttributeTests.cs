using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Validation;

namespace DRN.Test.Unit.Tests.Framework.Hosting;

public class FileUploadAttributeTests
{
    [Theory]
    [DataInlineUnit("image.PnG", 1024, true)]
    [DataInlineUnit("image.jpeg", 1, true)]
    [DataInlineUnit("image.jpg", 1025, false)]
    [DataInlineUnit("image.png", 0, false)]
    [DataInlineUnit("image.png.exe", 1, false)]
    [DataInlineUnit("image", 1, false)]
    public void Validation_Should_Use_Only_Length_And_Final_Extension(string fileName, int length, bool valid)
    {
        var attribute = new FileUploadAttribute(1024, ".jpg", ".jpeg", ".png");
        var file = Substitute.For<IFormFile>();
        file.Length.Returns(length);
        file.FileName.Returns(fileName);

        attribute.IsValid(file).Should().Be(valid);

        file.DidNotReceive().OpenReadStream();
        _ = file.DidNotReceive().ContentType;
    }

    [Fact]
    public void Validation_Should_Leave_Missing_Files_To_Required_And_Respect_Custom_Errors()
    {
        var attribute = new FileUploadAttribute(128, ".png") { ErrorMessage = "Select a smaller {0}." };
        var file = Substitute.For<IFormFile>();
        file.Length.Returns(129);
        var context = new ValidationContext(file) { MemberName = "Picture", DisplayName = "picture" };

        attribute.GetValidationResult(null, context).Should().BeNull();
        var result = attribute.GetValidationResult(file, context);

        result!.ErrorMessage.Should().Be("Select a smaller picture.");
        result.MemberNames.Should().Equal("Picture");
        file.DidNotReceive().OpenReadStream();
    }

    [Fact]
    public void Validation_Should_Select_Localized_Errors_Without_Changing_The_Shared_Resource()
    {
        var attribute = new FileUploadAttribute(128, ".png", ".jpg")
        {
            ErrorMessageResourceType = typeof(UploadMessages),
            ErrorMessageResourceName = nameof(UploadMessages.Invalid),
            EmptyFileResourceName = nameof(UploadMessages.Empty),
            TooLargeResourceName = nameof(UploadMessages.TooLarge)
        };
        var file = Substitute.For<IFormFile>();
        file.FileName.Returns("picture.gif");
        var context = new ValidationContext(file) { MemberName = "Picture", DisplayName = "Photo" };

        Check(0, "Photo is empty.");
        Check(129, "Photo cannot exceed 128 bytes.");
        Check(1, "Photo is invalid.");
        attribute.InvalidExtensionResourceName = nameof(UploadMessages.Extension);
        Check(1, "Photo must have one of these extensions (.png, .jpg).");
        attribute.FormatErrorMessage("Photo").Should().Be("Photo is invalid.");
        file.DidNotReceive().OpenReadStream();

        void Check(long length, string expected)
        {
            file.Length.Returns(length);
            var result = attribute.GetValidationResult(file, context);
            Assert.NotNull(result);
            result.ErrorMessage.Should().Be(expected);
            result.MemberNames.Should().Equal("Picture");
        }
    }

    [Fact]
    public void Validation_Should_Use_Defaults_For_Unspecified_Reasons_And_Reject_Unknown_Resources()
    {
        var attribute = new FileUploadAttribute(128, ".png")
        {
            ErrorMessageResourceType = typeof(UploadMessages),
            TooLargeResourceName = "Unknown"
        };
        var file = Substitute.For<IFormFile>();
        var context = new ValidationContext(file);
        attribute.GetValidationResult(file, context)!.ErrorMessage.Should().Be("Choose a non-empty file.");

        file.Length.Returns(129);
        var validate = () => attribute.GetValidationResult(file, context);
        validate.Should().ThrowExactly<InvalidOperationException>();
    }

    private static class UploadMessages
    {
        public static string Invalid => "{0} is invalid.";
        public static string Empty => "{0} is empty.";
        public static string TooLarge => "{0} cannot exceed {1} bytes.";
        public static string Extension => "{0} must have one of these extensions ({1}).";
    }

    [Fact]
    public void Constructor_Should_Reject_Invalid_Limits_And_Extensions()
    {
        var invalidSize = () => new FileUploadAttribute(0, ".png");
        var missing = () => new FileUploadAttribute(1024);
        var noDot = () => new FileUploadAttribute(1024, "png");
        var compound = () => new FileUploadAttribute(1024, ".png.exe");

        invalidSize.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName("maxBytes");
        missing.Should().ThrowExactly<ArgumentException>().WithParameterName("extensions");
        noDot.Should().ThrowExactly<ArgumentException>().WithParameterName("extensions");
        compound.Should().ThrowExactly<ArgumentException>().WithParameterName("extensions");
    }
}
