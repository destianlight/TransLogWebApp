using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Driver;

public class LoginModel(LoginService logins) : LoginPageBase(logins, LoginArea.Driver)
{
    protected override string FailedText => "Login failed. Check your cell number and your password.";
}
