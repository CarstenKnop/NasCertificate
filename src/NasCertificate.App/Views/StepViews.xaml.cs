using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NasCertificate.App.ViewModels;

namespace NasCertificate.App.Views;

/// <summary>
/// Code-behind for the step templates. It exists for one reason: a password box does not
/// offer its content for data binding - deliberately - so the two secret fields are read
/// here, handed over once, and cleared.
/// </summary>
internal sealed partial class StepViews : ResourceDictionary
{
    public StepViews() => InitializeComponent();

    private void OnSignIn(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PasswordBox box, DataContext: ConnectStepViewModel step })
        {
            SignIn(box, step);
        }
    }

    private void OnPasswordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return && sender is PasswordBox { DataContext: ConnectStepViewModel step } box)
        {
            e.Handled = true;
            SignIn(box, step);
        }
    }

    private void OnUseToken(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: PasswordBox box, DataContext: TokenStepViewModel step })
        {
            UseToken(box, step);
        }
    }

    private void OnTokenKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return && sender is PasswordBox { DataContext: TokenStepViewModel step } box)
        {
            e.Handled = true;
            UseToken(box, step);
        }
    }

    private static void SignIn(PasswordBox box, ConnectStepViewModel step)
    {
        var password = box.Password;
        box.Clear();

        step.SignIn(password);
    }

    private static void UseToken(PasswordBox box, TokenStepViewModel step)
    {
        var token = box.Password;
        box.Clear();

        step.UseToken(token);
    }
}
