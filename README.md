# mrController

O mrController corrige o alcance analógico de LT e RT no Windows 11 x64. Aceita controles XInput USB e controles USB ou Bluetooth com mapeamento no SDL e interface HID identificável pelo Windows. O Xbox 360 virtual repassa os comandos padrão e a vibração nos modelos compatíveis. Os limites de LT e RT são independentes e salvos por modelo.

## Instalação

1. Instale os drivers oficiais do [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/tag/v1.22.0) e do [HidHide](https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0). Se o Windows solicitar uma reinicialização, conclua essa etapa.
2. Abra [Releases](../../releases), baixe o ZIP para Windows 11 e extraia tudo. Execute **Instalar.cmd**. O programa fica em **Documentos → mrController** e também aparece no menu Iniciar.
3. Conecte o controle, abra o mrController e selecione **Ativar correção**. Pressione um gatilho até o fim e ajuste **Máximo físico** ao valor exibido em **Original**. Se o valor oscilar no fim, use o menor valor sustentado.

Marque **Iniciar com o Windows** para abrir o mrController ao entrar na sua conta. **Continuar em segundo plano ao fechar a janela** mantém a correção ativa ao clicar no X. Use o ícone perto do relógio para reabrir a janela ou selecionar **Sair**. Com a opção desmarcada, o X encerra o aplicativo.

Ao desativar a correção ou sair do aplicativo, o controle físico volta a ficar disponível. A instalação registra um auxiliar que reconecta somente a porta USB do 8BitDo. Para outros modelos, jogos ou navegadores que já abriram o controle físico podem precisar ser reabertos depois da ativação. O app usa um controle por vez. Recursos como giroscópio, touchpad e gatilhos adaptativos ficam fora do padrão Xbox 360.

Para remover o aplicativo e seu auxiliar, execute **Desinstalar.cmd** da pasta extraída. Mantenha os drivers se outros programas os usarem.

## Compilação

Compile a interface com o SDK do .NET 10 para Windows x64.

```powershell
powershell -ExecutionPolicy Bypass -File Install\Obter-SDL.ps1
dotnet publish mrController.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

Para compilar o auxiliar USB com o .NET Framework incluído no Windows 11, use o seguinte comando na raiz do repositório.

```powershell
New-Item -ItemType Directory -Force dist\Install | Out-Null
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /r:System.Runtime.Serialization.dll /out:dist\Install\mrController.Usb.exe UsbPort.cs UsbHelper\Program.cs
```

O auxiliar é chamado sob demanda pelo Agendador de Tarefas. Sua cópia fica em Program Files, com escrita restrita a administradores. O binário da interface em Documentos é iniciado com os privilégios normais da conta. O projeto usa a licença MIT. As licenças dos componentes externos estão na pasta `Licenses`.
