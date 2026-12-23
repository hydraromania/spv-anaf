using System;
using System.Security.Cryptography.X509Certificates;
using System.Windows;

namespace SpvAnaf.App;

public class CertViewModel
{
    public X509Certificate2 Certificate { get; set; } = null!;
    public string DisplayName { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Validity { get; set; } = string.Empty;
    public string CUI { get; set; } = string.Empty;
}

public sealed partial class CertificateSelectWindow : Window
{
    public X509Certificate2? SelectedCertificate { get; private set; }

    public CertificateSelectWindow(X509Certificate2Collection certs)
    {
        InitializeComponent();
        var list = new System.Collections.Generic.List<CertViewModel>();

        foreach (var cert in certs)
        {
            var subject = cert.Subject;
            var name = cert.GetNameInfo(X509NameType.SimpleName, false);
            if (string.IsNullOrWhiteSpace(name))
                name = subject;

            var issuer = cert.Issuer;
            if (issuer.Contains("Alfasign", StringComparison.OrdinalIgnoreCase)) issuer = "AlfaSign";
            else if (issuer.Contains("Transcent", StringComparison.OrdinalIgnoreCase)) issuer = "Transcend";
            else if (issuer.Contains("CertSIGN", StringComparison.OrdinalIgnoreCase)) issuer = "CertSIGN";
            else if (issuer.Contains("DigiSign", StringComparison.OrdinalIgnoreCase)) issuer = "DigiSign";

            string cui = string.Empty;
            var parts = subject.Split(new[] { ',', '=' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].Trim().Equals("OID.2.5.4.97", StringComparison.OrdinalIgnoreCase) ||
                    parts[i].Trim().Equals("CUI", StringComparison.OrdinalIgnoreCase) ||
                    parts[i].Trim().Equals("CIF", StringComparison.OrdinalIgnoreCase) ||
                    parts[i].Trim().Equals("SERIALNUMBER", StringComparison.OrdinalIgnoreCase))
                {
                    cui = parts[i + 1].Trim();
                    break;
                }
            }

            list.Add(new CertViewModel
            {
                Certificate = cert,
                DisplayName = name,
                Issuer = issuer,
                Validity = $"{cert.NotBefore:yyyy-MM-dd} - {cert.NotAfter:yyyy-MM-dd}",
                CUI = cui
            });
        }

        CertsGrid.ItemsSource = list;
        if (list.Count > 0)
            CertsGrid.SelectedIndex = 0;
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        if (CertsGrid.SelectedItem is CertViewModel vm)
        {
            SelectedCertificate = vm.Certificate;
            DialogResult = true;
            Close();
        }
        else
        {
            MessageBox.Show("Vă rugăm să selectați un certificat din listă.", "Certificat", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
