using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.SysAdmin;

public class LoginModel(LoginService logins) : LoginPageBase(logins, LoginArea.SysAdmin)
{
    protected override string FailedText => "Login failed. Check your email and your password.";
}
