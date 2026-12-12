# mrController

O mrController corrige o alcance analógico de LT e RT do 8BitDo Ultimate C 2.4G no Windows 11 x64. O aplicativo repassa os demais comandos e a vibração por um controle Xbox 360 virtual. Os limiares de LT e RT são independentes e os valores físicos e corrigidos aparecem em tempo real.

## Instalação

1. Instale os drivers oficiais do [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0) e do [HidHide](https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0). Se o Windows solicitar uma reinicialização, conclua essa etapa.
2. Abra [Releases](../../releases), baixe o ZIP para Windows 11 e extraia tudo. Execute **Instalar.cmd**. O programa fica em **Documentos → mrController** e também aparece no menu Iniciar.
3. Ligue o 8BitDo em modo XInput. Abra o mrController e selecione **Ativar correção**. Pressione um gatilho até o fim e ajuste **Máximo físico** ao valor exibido em **Original**. Se o valor oscilar no fim, use o menor valor sustentado.

Marque **Iniciar com o Windows** para abrir o mrController ao entrar na sua conta. O aplicativo recupera o último estado da correção. A instalação pede autorização para registrar um auxiliar do Windows que reconecta apenas a porta USB do 8BitDo quando necessário, inclusive se um jogo ou navegador já tiver aberto o controle original.

Ao desativar a correção ou fechar a janela, o controle físico volta a ficar disponível. Para remover o aplicativo e seu auxiliar, execute **Desinstalar.cmd** da pasta extraída. Mantenha os drivers se outros programas os usarem.

## Compilação

Compile a interface com o SDK do .NET 10 para Windows x64.

```powershell
dotnet publish mrController.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Para compilar o auxiliar USB com o .NET Framework incluído no Windows 11, use o seguinte comando na raiz do repositório.

```powershell
New-Item -ItemType Directory -Force dist\Install | Out-Null
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /r:System.Runtime.Serialization.dll /out:dist\Install\mrController.Usb.exe UsbPort.cs UsbHelper\Program.cs
```

O auxiliar é chamado sob demanda pelo Agendador de Tarefas. Sua cópia fica em Program Files, com escrita restrita a administradores. O binário da interface em Documentos é iniciado com os privilégios normais da conta. O projeto usa a licença MIT. As licenças dos componentes externos estão na pasta `Licenses`.
