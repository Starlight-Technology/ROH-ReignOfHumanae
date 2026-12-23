using AutoMapper;

using FluentValidation;

using Microsoft.Extensions.Logging.Abstractions;

using ROH.Context.Account;
using ROH.Context.Account.Interface;
using ROH.Context.Account.Repository;
using ROH.Mapping.Account;
using ROH.Service.Account;
using ROH.Service.Account.Interface;
using ROH.Service.Authentication;
using ROH.Service.Authentication.Interface;
using ROH.Service.Exception;
using ROH.Service.Exception.Communication;
using ROH.Service.Exception.Interface;
using ROH.StandardModels.Account;
using ROH.Validations.Account;

namespace ROH.Api.Login;

public static class LoginEndpoints
{
    public static void AddLoginServices(this IServiceCollection services)
    {
        services.AddScoped<IAccountContext, AccountContext>();
        services.AddScoped<IUserRepository, UserRepository>();

        services.AddScoped<ILoginService, LoginService>();
        services.AddScoped<IUserService, UserService>();
        services.AddScoped<IAuthService, AuthService>();

        services.AddScoped<IValidator<UserModel>, UserModelValidator>();
        services.AddScoped<IValidator<LoginModel>, LoginModelValidator>();

        services.AddScoped<IExceptionHandler, ExceptionHandler>();
        services.AddScoped<ILogService, LogService>();

        // Auto Mapper Configurations
        MapperConfiguration mappingConfig = new(
            mc =>
            {
                mc.AddProfile(new UserMapping());
                mc.AddProfile(new AccountMapping());
            },
            NullLoggerFactory.Instance);

        IMapper mapper = mappingConfig.CreateMapper();
        services.AddSingleton(mapper);
    }

    public static void MapLogin(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("Login", (ILoginService service, LoginModel model, CancellationToken token) =>
            service.LoginAsync(model, token)).WithName("Login");
    }
}
