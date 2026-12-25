using System;
using System.Windows;
using Anaquel.Feeds;

namespace Anaquel
{
    /// <summary>Name and address of one RSS source.</summary>
    internal sealed partial class FeedSourceDialog : Window
    {
        public FeedSource Result { get; private set; }

        public FeedSourceDialog(FeedSource existing)
        {
            InitializeComponent();
            Title = existing == null ? "Añadir fuente RSS" : "Editar fuente RSS";
            NameBox.Text = existing?.Name ?? "";
            UrlBox.Text = existing?.Url ?? "";
            OkButton.Click += (_, __) => Accept();
            Loaded += (_, __) => (existing == null ? UrlBox : NameBox).Focus();
        }

        void Accept()
        {
            var url = UrlBox.Text.Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            {
                ErrorText.Text = "La dirección debe empezar por http:// o https://";
                return;
            }
            var name = NameBox.Text.Trim();
            Result = new FeedSource { Name = name.Length > 0 ? name : uri.Host, Url = url };
            DialogResult = true;
        }
    }
}
