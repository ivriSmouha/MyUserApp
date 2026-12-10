using MyUserApp.Services;
using System.Windows;

namespace MyUserApp.Views
{
    /// <summary>Asks for a new password twice (H8). <see cref="NewPassword"/> is set when the user presses OK.</summary>
    public partial class ChangePasswordWindow : Window
    {
        private readonly string _username;

        public ChangePasswordWindow(string title, string username)
        {
            InitializeComponent();
            _username = username;
            Heading.Text = $"{title}: {username}";
        }

        public string NewPassword { get; private set; }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (First.Password != Second.Password) { Problem.Text = "The two passwords are not the same."; return; }
            string problem = PasswordHasher.Problem(First.Password, _username);
            if (problem != null) { Problem.Text = problem; return; }
            NewPassword = First.Password;
            DialogResult = true;
        }
    }
}
