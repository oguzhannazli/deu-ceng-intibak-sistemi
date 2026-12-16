using System.Windows;
using System.Windows.Input;

namespace IntibakUygulamasi;

public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => txtEmail.Focus();
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && btnGiris.IsEnabled)
        {
            btnGiris_Click(sender, e);
        }
    }

    private async void btnGiris_Click(object sender, RoutedEventArgs e)
    {
        brdHata.Visibility = Visibility.Collapsed;
        lblHata.Text = string.Empty;

        string email = txtEmail.Text.Trim();
        string password = pwbSifre.Password;

        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            ShowError("Lütfen e-posta ve şifre alanlarını doldurunuz.");
            return;
        }

        SetLoading(true);
        try
        {
            await AppServices.Auth.SignInWithEmailPasswordAsync(email, password);

            var mainWindow = new MainWindow();
            mainWindow.Show();
            Close();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            SetLoading(false);
        }
    }

    private void SetLoading(bool isLoading)
    {
        btnGiris.IsEnabled = !isLoading;
        txtEmail.IsEnabled = !isLoading;
        pwbSifre.IsEnabled = !isLoading;
        btnGiris.Content = isLoading ? "Doğrulanıyor..." : "Giriş Yap";
    }

    private void ShowError(string message)
    {
        lblHata.Text = message;
        brdHata.Visibility = Visibility.Visible;
    }
}
