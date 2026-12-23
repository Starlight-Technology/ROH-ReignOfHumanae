//-----------------------------------------------------------------------
// <copyright file="GameVersionFileModelValidator.cs" company="Starlight-Technology">
//     Author: https://github.com/Starlight-Technology/ROH-ReignOfHumanae
//     Copyright (c) Starlight-Technology. All rights reserved.
// </copyright>
//-----------------------------------------------------------------------
using FluentValidation;

using ROH.StandardModels.Version;

namespace ROH.Validations.Version;

public class GameVersionFileModelValidator : AbstractValidator<GameVersionFileModel>
{
    private const long MaxUploadBytes = 134_217_728;

    public GameVersionFileModelValidator()
    {
        _ = RuleFor(f => f.GameVersion).NotNull().SetValidator(new GameVersionModelValidator()!);
        _ = RuleFor(f => f.Content).NotEmpty();
        _ = RuleFor(f => f.Format).NotNull();
        _ = RuleFor(f => f.Name).NotEmpty();
        _ = RuleFor(f => f.Size).GreaterThan(0).LessThanOrEqualTo(MaxUploadBytes);
        _ = RuleFor(f => f).Must(file => file.Content is not null && file.Content.LongLength == file.Size)
            .WithMessage("File size does not match the uploaded content.");
    }
}
