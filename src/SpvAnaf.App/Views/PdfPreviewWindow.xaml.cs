using System;
using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace SpvAnaf.App.Views;

/// <summary>Previzualizare PDF sau HTML offline în aplicație prin Edge WebView2.</summary>
public partial class PdfPreviewWindow : Window
{
    private readonly string? _pdfPath;
    private readonly string? _htmlContent;

    public PdfPreviewWindow(string pdfPath)
    {
        _pdfPath = pdfPath;
        InitializeComponent();
        Title = $"Previzualizare PDF — {Path.GetFileName(pdfPath)}";
        Loaded += OnLoaded;
    }

    private PdfPreviewWindow(string title, string htmlContent)
    {
        _htmlContent = htmlContent;
        InitializeComponent();
        Title = title;
        Loaded += OnLoaded;
    }

    public static PdfPreviewWindow FromHtml(string title, string htmlContent) =>
        new(title, htmlContent);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await Browser.EnsureCoreWebView2Async();
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            Browser.CoreWebView2.DocumentTitleChanged += (_, _) => StatusText.Visibility = Visibility.Collapsed;
            Browser.CoreWebView2.NavigationCompleted += OnNavigationCompleted;

            if (_htmlContent is not null)
            {
                Browser.NavigateToString(_htmlContent);
            }
            else if (_pdfPath is not null)
            {
                Browser.Source = new Uri(_pdfPath);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = _pdfPath is not null
                ? $"Nu pot inițializa WebView2 ({ex.Message}). Deschid PDF-ul în aplicația implicită."
                : $"Nu pot inițializa WebView2 ({ex.Message}).";
            if (_pdfPath is not null)
                OpenInDefaultApp();
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
        {
            StatusText.Visibility = Visibility.Collapsed;
        }
        else if (_pdfPath is not null)
        {
            StatusText.Text = "Eroare la deschiderea PDF-ului în viewer; îl deschid în aplicația implicită.";
            OpenInDefaultApp();
        }
    }

    private void OpenInDefaultApp()
    {
        if (_pdfPath is null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = _pdfPath,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignorăm dacă nu există viewer implicit; textul de eroare rămâne afișat.
        }
    }
}
