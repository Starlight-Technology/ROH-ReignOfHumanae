using ROH.StandardModels.Version;
using ROH.Validations.Version;

namespace ROH.Test.Version;

public class GameVersionFileModelValidatorTests
{
    [Theory]
    [InlineData(183_307_408, true)]
    [InlineData(268_435_456, true)]
    [InlineData(268_435_457, false)]
    public void SizeRuleAllowsLargeBuildFilesAndKeepsContentCheck(long size, bool allowed)
    {
        var file = new GameVersionFileModel { Size = size, Content = [1] };
        var errors = new GameVersionFileModelValidator().Validate(file).Errors;

        Assert.Equal(allowed, errors.All(error => error.PropertyName != nameof(file.Size)));
        Assert.Contains(errors, error => error.ErrorMessage == "File size does not match the uploaded content.");
    }
}
