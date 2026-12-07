#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\publish\win-x64"
#endif

#define AppName "HyperState"
#define AppPublisher "Pavlo Dergachov"
#define AppExeName "HyperState.exe"
#define AppUrl "https://github.com/pdergachev2018/HyperState"

[Setup]
AppId={{7B2E4E4A-8C3B-4A6D-9B25-3F1D6D7B21E8}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
AppUpdatesURL={#AppUrl}
DefaultDirName={autopf}\{#AppName}
DisableDirPage=no
UsePreviousAppDir=yes
DefaultGroupName={#AppName}
AllowNoIcons=yes
ShowLanguageDialog=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\dist
OutputBaseFilename={#AppName}-v{#AppVersion}-Setup
SetupIconFile=..\Assets\HyperState.ico
UninstallDisplayIcon={app}\{#AppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\HyperState_SingleInstance
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "dutch"; MessagesFile: "compiler:Languages\Dutch.isl"
Name: "czech"; MessagesFile: "compiler:Languages\Czech.isl"
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"

[CustomMessages]
english.AutoStartTask=Run HyperState when Windows starts
english.LaunchApp=Launch HyperState now
english.AppLangPageTitle=Application Language
english.AppLangPageDesc=Choose the display language for HyperState.
english.AppLangPageSubDesc=You can change the language anytime later in Settings.

ukrainian.AutoStartTask=Запускати HyperState разом із Windows
ukrainian.LaunchApp=Запустити HyperState зараз
ukrainian.AppLangPageTitle=Мова додатку
ukrainian.AppLangPageDesc=Оберіть мову інтерфейсу HyperState.
ukrainian.AppLangPageSubDesc=Ви зможете змінити мову в будь-який момент у Налаштуваннях.

german.AutoStartTask=HyperState mit Windows starten
german.LaunchApp=HyperState jetzt starten
german.AppLangPageTitle=Anwendungssprache
german.AppLangPageDesc=Wählen Sie die Anzeigesprache für HyperState.
german.AppLangPageSubDesc=Sie können die Sprache jederzeit später in den Einstellungen ändern.

french.AutoStartTask=Lancer HyperState au démarrage de Windows
french.LaunchApp=Lancer HyperState maintenant
french.AppLangPageTitle=Langue de l'application
french.AppLangPageDesc=Choisissez la langue d'affichage de HyperState.
french.AppLangPageSubDesc=Vous pouvez modifier la langue à tout moment dans les Paramètres.

spanish.AutoStartTask=Iniciar HyperState con Windows
spanish.LaunchApp=Iniciar HyperState ahora
spanish.AppLangPageTitle=Idioma de la aplicación
spanish.AppLangPageDesc=Elija el idioma de visualización para HyperState.
spanish.AppLangPageSubDesc=Puede cambiar el idioma en cualquier momento en Configuración.

italian.AutoStartTask=Avvia HyperState con Windows
italian.LaunchApp=Avvia HyperState ora
italian.AppLangPageTitle=Lingua dell'applicazione
italian.AppLangPageDesc=Scegli la lingua di visualizzazione per HyperState.
italian.AppLangPageSubDesc=Puoi cambiare la lingua in qualsiasi momento nelle Impostazioni.

polish.AutoStartTask=Uruchamiaj HyperState z systemem Windows
polish.LaunchApp=Uruchom HyperState teraz
polish.AppLangPageTitle=Język aplikacji
polish.AppLangPageDesc=Wybierz język wyświetlania dla HyperState.
polish.AppLangPageSubDesc=Możesz zmienić język w dowolnym momencie w Ustawieniach.

portuguese.AutoStartTask=Iniciar o HyperState com o Windows
portuguese.LaunchApp=Iniciar o HyperState agora
portuguese.AppLangPageTitle=Idioma da aplicação
portuguese.AppLangPageDesc=Escolha o idioma de apresentação do HyperState.
portuguese.AppLangPageSubDesc=Pode alterar o idioma a qualquer momento nas Definições.

dutch.AutoStartTask=HyperState starten met Windows
dutch.LaunchApp=HyperState nu starten
dutch.AppLangPageTitle=Taal van de toepassing
dutch.AppLangPageDesc=Kies de weergavetaal voor HyperState.
dutch.AppLangPageSubDesc=U kunt de taal op elk gewenst moment wijzigen in Instellingen.

czech.AutoStartTask=Spustit HyperState při startu Windows
czech.LaunchApp=Spustit HyperState nyní
czech.AppLangPageTitle=Jazyk aplikace
czech.AppLangPageDesc=Vyberte jazyk rozhraní pro HyperState.
czech.AppLangPageSubDesc=Jazyk můžete kdykoli později změnit v Nastavení.

turkish.AutoStartTask=Windows başlangıcında HyperState'i çalıştır
turkish.LaunchApp=HyperState'i şimdi başlat
turkish.AppLangPageTitle=Uygulama Dili
turkish.AppLangPageDesc=HyperState için görüntüleme dilini seçin.
turkish.AppLangPageSubDesc=Dili istediğiniz zaman Ayarlar menüsünden değiştirebilirsiniz.

japanese.AutoStartTask=Windows 起動時に HyperState を実行する
japanese.LaunchApp=今すぐ HyperState を起動する
japanese.AppLangPageTitle=アプリケーションの言語
japanese.AppLangPageDesc=HyperState の表示言語を選択してください。
japanese.AppLangPageSubDesc=言語は後から「設定」メニューでいつでも変更できます。

[Tasks]
Name: "autostart"; Description: "{cm:AutoStartTask}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "HyperState"; ValueData: """{app}\{#AppExeName}"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#AppExeName}"; Parameters: "--set-language={code:GetSelectedAppLanguage} --apply-settings-only"; Flags: runhidden waituntilterminated
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[Code]
var
  AppLangPage: TInputOptionWizardPage;

procedure InitializeWizard;
begin
  AppLangPage := CreateInputOptionPage(
    wpSelectDir,
    ExpandConstant('{cm:AppLangPageTitle}'),
    ExpandConstant('{cm:AppLangPageDesc}'),
    ExpandConstant('{cm:AppLangPageSubDesc}'),
    True,
    True
  );

  AppLangPage.Add('English');
  AppLangPage.Add('Українська');
  AppLangPage.Add('Deutsch');
  AppLangPage.Add('Français');
  AppLangPage.Add('Español');
  AppLangPage.Add('Italiano');
  AppLangPage.Add('Polski');
  AppLangPage.Add('Português');
  AppLangPage.Add('Nederlands');
  AppLangPage.Add('Čeština');
  AppLangPage.Add('Türkçe');
  AppLangPage.Add('日本語');

  if ActiveLanguage = 'ukrainian' then
    AppLangPage.SelectedValueIndex := 1
  else if ActiveLanguage = 'german' then
    AppLangPage.SelectedValueIndex := 2
  else if ActiveLanguage = 'french' then
    AppLangPage.SelectedValueIndex := 3
  else if ActiveLanguage = 'spanish' then
    AppLangPage.SelectedValueIndex := 4
  else if ActiveLanguage = 'italian' then
    AppLangPage.SelectedValueIndex := 5
  else if ActiveLanguage = 'polish' then
    AppLangPage.SelectedValueIndex := 6
  else if ActiveLanguage = 'portuguese' then
    AppLangPage.SelectedValueIndex := 7
  else if ActiveLanguage = 'dutch' then
    AppLangPage.SelectedValueIndex := 8
  else if ActiveLanguage = 'czech' then
    AppLangPage.SelectedValueIndex := 9
  else if ActiveLanguage = 'turkish' then
    AppLangPage.SelectedValueIndex := 10
  else if ActiveLanguage = 'japanese' then
    AppLangPage.SelectedValueIndex := 11
  else
    AppLangPage.SelectedValueIndex := 0;
end;

function GetSelectedAppLanguage(Param: String): String;
begin
  case AppLangPage.SelectedValueIndex of
    1:  Result := 'uk';
    2:  Result := 'de';
    3:  Result := 'fr';
    4:  Result := 'es';
    5:  Result := 'it';
    6:  Result := 'pl';
    7:  Result := 'pt';
    8:  Result := 'nl';
    9:  Result := 'cs';
    10: Result := 'tr';
    11: Result := 'ja';
  else
    Result := 'en';
  end;
end;
