using System.Diagnostics;
using System.Runtime.Versioning;

namespace Pitstop.Install;

[SupportedOSPlatform("windows")]
public static class RegistroInstalacao
{
    public const string ChaveUninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Pitstop";

    /// <summary>Atualiza versão/ícone em "Aplicativos instalados" (HKCU). Não cria registro: pacote portátil
    /// e cópias em outro local não alteram a instalação registrada.</summary>
    public static void Atualizar(string destino)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ChaveUninstall, writable: true);
        if (key == null) return;

        var registrado = key.GetValue("InstallLocation") as string;
        if (string.IsNullOrWhiteSpace(registrado) ||
            !string.Equals(Path.GetFullPath(registrado).TrimEnd('\\'),
                           Path.GetFullPath(destino).TrimEnd('\\'),
                           StringComparison.OrdinalIgnoreCase))
            return;

        var exe = PacoteLayout.Caminho(destino, PacoteLayout.ExecutavelPrincipal);
        var versao = FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0] ?? "";
        if (versao != "") key.SetValue("DisplayVersion", versao, Microsoft.Win32.RegistryValueKind.String);
        key.SetValue("DisplayIcon", exe + ",0", Microsoft.Win32.RegistryValueKind.String);
        key.SetValue("InstallLocation", destino, Microsoft.Win32.RegistryValueKind.String);
    }
}
