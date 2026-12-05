using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using HyperState.Localization;
using HyperState.Native;
using Microsoft.Win32;

namespace HyperState.UI;

/// <summary>
/// Clean Windows 11-styled About dialog showing HyperState version, description, author, and GitHub link.
/// </summary>
public sealed class AboutForm : Form
{
    public const string RepositoryUrl = "https://github.com/pdergachev2018/HyperState";

    public AboutForm(LocalizationManager loc)
    {
        bool darkMode = !IsLightAppTheme();

        Text = loc.Get("About_Title");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 296);
        ShowInTaskbar = true;

        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath); }
            catch { /* fallback to default */ }
        }

        Color bgColor = darkMode ? Color.FromArgb(32, 32, 32) : Color.FromArgb(249, 249, 249);
        Color fgColor = darkMode ? Color.FromArgb(242, 242, 242) : Color.FromArgb(24, 24, 24);
        Color mutedColor = darkMode ? Color.FromArgb(170, 170, 170) : Color.FromArgb(96, 96, 96);
        Color linkColor = darkMode ? Color.FromArgb(96, 205, 255) : Color.FromArgb(0, 103, 192);
        Color buttonBg = darkMode ? Color.FromArgb(48, 48, 48) : Color.FromArgb(236, 236, 236);
        Color borderColor = darkMode ? Color.FromArgb(70, 70, 70) : Color.FromArgb(204, 204, 204);

        BackColor = bgColor;
        ForeColor = fgColor;

        if (darkMode)
        {
            HandleCreated += (_, _) =>
            {
                int useDark = 1;
                Win32Native.DwmSetWindowAttribute(Handle, Win32Native.DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            };
        }

        var iconBox = new PictureBox
        {
            Size = new Size(48, 48),
            Location = new Point(24, 22),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = Icon?.ToBitmap()
        };

        var titleLabel = new Label
        {
            Text = "HyperState",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = fgColor,
            AutoSize = true,
            Location = new Point(84, 20)
        };

        string versionText = GetDisplayVersion();
        var versionLabel = new Label
        {
            Text = loc.Format("About_Version", versionText),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = mutedColor,
            AutoSize = true,
            Location = new Point(86, 50)
        };

        var descriptionLabel = new Label
        {
            Text = loc.Get("About_Description"),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = fgColor,
            Location = new Point(24, 86),
            Size = new Size(392, 86)
        };

        var authorLabel = new Label
        {
            Text = loc.Get("About_Author"),
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = mutedColor,
            AutoSize = true,
            MaximumSize = new Size(392, 0),
            Location = new Point(24, 174)
        };

        var repoHeaderLabel = new Label
        {
            Text = $"{loc.Get("About_GitHub")}:",
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            ForeColor = mutedColor,
            AutoSize = true,
            MaximumSize = new Size(392, 0),
            Location = new Point(24, 196)
        };

        var repoLink = new LinkLabel
        {
            Text = RepositoryUrl,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
            LinkColor = linkColor,
            ActiveLinkColor = linkColor,
            VisitedLinkColor = linkColor,
            AutoSize = true,
            MaximumSize = new Size(392, 0),
            Location = new Point(24, 216)
        };
        repoLink.LinkClicked += (_, _) => OpenUrl(RepositoryUrl);

        var closeButton = new Button
        {
            Text = loc.Get("About_Close"),
            Size = new Size(92, 32),
            Location = new Point(324, 248),
            FlatStyle = FlatStyle.Flat,
            BackColor = buttonBg,
            ForeColor = fgColor,
            Cursor = Cursors.Hand
        };
        closeButton.FlatAppearance.BorderColor = borderColor;
        closeButton.FlatAppearance.BorderSize = 1;
        closeButton.Click += (_, _) => Close();

        AcceptButton = closeButton;
        CancelButton = closeButton;

        Controls.AddRange(new Control[]
        {
            iconBox,
            titleLabel,
            versionLabel,
            descriptionLabel,
            authorLabel,
            repoHeaderLabel,
            repoLink,
            closeButton
        });
    }

    private static string GetDisplayVersion()
    {
        var assembly = Assembly.GetExecutingAssembly();
        string? infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            int plusIndex = infoVersion.IndexOf('+');
            return plusIndex > 0 ? infoVersion[..plusIndex] : infoVersion;
        }

        Version? version = assembly.GetName().Version;
        return version is not null ? $"{version.Major}.{version.Minor}.{version.Build}" : "1.0.0";
    }

    private static bool IsLightAppTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }
}
