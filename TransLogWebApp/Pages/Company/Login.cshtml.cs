using TransLogWebApp.Security;

namespace TransLogWebApp.Pages.Company;

public class LoginModel(LoginService logins) : LoginPageBase(logins, LoginArea.Company)
{
    protected override string FailedText => "Login failed. Check your email or cell number and your password.";
}
