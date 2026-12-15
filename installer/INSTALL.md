# Installing Blasphemous CoopLocal / Instalar Blasphemous CoopLocal

**[English](#english)** · **[Español](#español)**

> **Note / Nota:** All players in an online session must run the **same version** of the mod.  
> Todos los jugadores de una partida en línea deben tener la **misma versión** del mod.

---

<a name="english"></a>
## 🇬🇧 English

### Windows

#### Option A — Graphical Setup (`BlasphemousCoopLocal_Setup.exe`) *(Recommended, works offline)*
1. Download **`BlasphemousCoopLocal_Setup.exe`** from the [GitHub Releases](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/releases) page.
2. Double-click it and confirm your **Blasphemous** folder (auto-detected from Steam/GOG).
3. Keep **"Instalar / actualizar BepInEx y el Modding API"** checked — everything is bundled inside the setup executable (no internet required).
4. Click **Install**, then launch Blasphemous normally through Steam or GOG.
- To uninstall later, use Windows **Installed Apps** or run `Modding/CoopLocal_uninstall/unins000.exe`.

#### Option B — Automated Script (`install.bat` / `install.ps1`)
1. Download and extract **`BlasphemousCoopLocal-1.0.0.zip`**.
2. Double-click **`install.bat`**.
   - Optional PowerShell flags:
     ```powershell
     powershell -ExecutionPolicy Bypass -File install.ps1 -GamePath "D:\Games\Blasphemous"
     ```
   - Add `-UpdateDeps` to force re-downloading the latest BepInEx + Modding API.
   - If BepInEx or Modding API are missing, the script downloads them automatically from BrandenEK's official repositories.
3. Launch Blasphemous. To uninstall, double-click **`uninstall.bat`**.

#### Option C — Manual Installation (Windows)
1. **Install BepInEx (Modding Tools):** download `win64.zip` from <https://github.com/BrandenEK/Blasphemous.ModdingTools> and extract it directly into your Blasphemous game folder (next to `Blasphemous.exe`, so `winhttp.dll` and `BepInEx/` are in the game root).
2. **Install Modding API:** download `ModdingAPI.zip` from <https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest> and extract it into `<GameFolder>/Modding/` (verify `<GameFolder>/Modding/plugins/ModdingAPI.dll` exists).
3. **Install CoopLocal:** extract `BlasphemousCoopLocal-1.0.0.zip` and copy **all contents of its `payload/` folder** into `<GameFolder>/Modding/`:
   - `<GameFolder>/Modding/plugins/CoopLocal.dll`
   - `<GameFolder>/Modding/lightning_frames.png`
   - `<GameFolder>/Modding/skull_base.png`
   - `<GameFolder>/Modding/skulls/`
4. Launch the game.

---

### Linux / Steam Deck

#### Option A — Automated Script (`install.sh`) *(Recommended)*
`install.sh` automatically detects whether you are running the **Native Linux** build (`Blasphemous.x86_64`) or **Windows via Proton** (`Blasphemous.exe`), installs the right BepInEx Modding Tools + Modding API if missing (requires `unzip` and `curl` or `wget`), and copies the mod into `Modding/`.

```bash
unzip BlasphemousCoopLocal-1.0.0.zip -d BlasphemousCoopLocal
cd BlasphemousCoopLocal
chmod +x install.sh
./install.sh
```

Useful flags:
- `--game-path /path/to/Blasphemous` — specify the game folder manually.
- `--update-deps` — force updating BepInEx and Modding API.
- `--uninstall` — remove CoopLocal while keeping your saves, config, and BepInEx.

**Required Steam Launch Option (Linux / Steam Deck):**
- **Native Linux (`Blasphemous.x86_64`):**
  1. Steam → **Blasphemous** → **Properties** → **Launch Options**
  2. Set:
     ```bash
     ./start_blas1_modded.sh %command%
     ```
- **Steam Play / Proton (`Blasphemous.exe`):**
  1. Steam → **Blasphemous** → **Properties** → **Launch Options**
  2. Set:
     ```bash
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```

#### Option B — Manual Installation (Linux / Steam Deck)
1. **Install BepInEx (Modding Tools)** in `<GameFolder>` (right-click Blasphemous in Steam → *Manage → Browse local files*):
   - **If using Native Linux** (`Blasphemous.x86_64` is in the folder): download `linux64.zip` from <https://github.com/BrandenEK/Blasphemous.ModdingTools>, extract it into `<GameFolder>`, and run:
     ```bash
     chmod +x "<GameFolder>/start_blas1_modded.sh"
     ```
     Then set Steam Launch Options to `./start_blas1_modded.sh %command%`.
   - **If using Proton** (`Blasphemous.exe` is in the folder): download `win64.zip` from <https://github.com/BrandenEK/Blasphemous.ModdingTools>, extract it into `<GameFolder>`, and set Steam Launch Options to `WINEDLLOVERRIDES="winhttp=n,b" %command%`.
2. **Install Modding API:** download `ModdingAPI.zip` from <https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest> and extract it into `<GameFolder>/Modding/` (`<GameFolder>/Modding/plugins/ModdingAPI.dll` must exist).
3. **Install CoopLocal:** copy **all contents of `payload/`** from `BlasphemousCoopLocal-1.0.0.zip` into `<GameFolder>/Modding/` so `<GameFolder>/Modding/plugins/CoopLocal.dll`, `skulls/`, `skull_base.png`, and `lightning_frames.png` are inside `Modding/`.
4. Launch the game from Steam.

---

### Configuration & Default Tools (`Modding/config/CoopLocal.cfg`)
- Created automatically on first launch. Leave `DebugMode = false` for normal play (debug hotkeys and overlays stay disabled).
- **Camera Target (`F10`)** and **Keyboard Swap (`F9`)** are enabled **by default** even with `DebugMode = false`, and both can also be changed from each player's Co-op Pause Menu (`Tab` / `Start`).

### Uninstall
Run `uninstall.bat` (Windows script), Windows Installed Apps (`Setup.exe`), `./install.sh --uninstall` (Linux), or manually remove `Modding/plugins/CoopLocal.dll`, `Modding/skulls/`, `Modding/skull_base.png`, and `Modding/lightning_frames.png`. Your save files and `Modding/config/CoopLocal.cfg` are preserved.

---

<a name="español"></a>
## 🇪🇸 Español

### Windows

#### Opción A — Setup gráfico (`BlasphemousCoopLocal_Setup.exe`) *(Recomendado, sin internet)*
1. Descarga **`BlasphemousCoopLocal_Setup.exe`** desde la página de [Releases en GitHub](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/releases).
2. Haz doble clic y confirma la carpeta de **Blasphemous** (se detecta automáticamente desde Steam/GOG).
3. Deja marcada la opción **"Instalar / actualizar BepInEx y el Modding API"**: todo viene incluido en el setup (no necesita conexión a internet).
4. Pulsa **Instalar** e inicia Blasphemous normalmente desde Steam o GOG.
- Para desinstalarlo más adelante usa **Aplicaciones instaladas** de Windows o `Modding/CoopLocal_uninstall/unins000.exe`.

#### Opción B — Script automático (`install.bat` / `install.ps1`)
1. Descarga y descomprime **`BlasphemousCoopLocal-1.0.0.zip`**.
2. Haz doble clic en **`install.bat`**.
   - Opciones en PowerShell:
     ```powershell
     powershell -ExecutionPolicy Bypass -File install.ps1 -GamePath "D:\Juegos\Blasphemous"
     ```
   - Añade `-UpdateDeps` para forzar la actualización de BepInEx y el Modding API.
   - Si faltan BepInEx o el Modding API, el script los descarga automáticamente desde los repositorios oficiales de BrandenEK.
3. Inicia Blasphemous. Para desinstalar haz doble clic en **`uninstall.bat`**.

#### Opción C — Instalación manual (Windows)
1. **Instala BepInEx (Modding Tools):** descarga `win64.zip` de <https://github.com/BrandenEK/Blasphemous.ModdingTools> y descomprímelo dentro de la carpeta del juego (junto a `Blasphemous.exe`, quedando `winhttp.dll` y `BepInEx/` en la raíz).
2. **Instala el Modding API:** descarga `ModdingAPI.zip` de <https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest> y descomprímelo dentro de `<CarpetaDelJuego>/Modding/` (debe existir `Modding/plugins/ModdingAPI.dll`).
3. **Instala CoopLocal:** descomprime `BlasphemousCoopLocal-1.0.0.zip` y copia **todo el contenido de su carpeta `payload/`** dentro de `<CarpetaDelJuego>/Modding/`:
   - `<CarpetaDelJuego>/Modding/plugins/CoopLocal.dll`
   - `<CarpetaDelJuego>/Modding/lightning_frames.png`
   - `<CarpetaDelJuego>/Modding/skull_base.png`
   - `<CarpetaDelJuego>/Modding/skulls/`
4. Inicia el juego.

---

### Linux / Steam Deck

#### Opción A — Script automático (`install.sh`) *(Recomendado)*
`install.sh` detecta automáticamente si usas la versión **nativa de Linux** (`Blasphemous.x86_64`) o **Windows mediante Proton** (`Blasphemous.exe`), descarga BepInEx (Modding Tools) y el Modding API si faltan (requiere `unzip` y `curl` o `wget`), y copia el mod en `Modding/`.

```bash
unzip BlasphemousCoopLocal-1.0.0.zip -d BlasphemousCoopLocal
cd BlasphemousCoopLocal
chmod +x install.sh
./install.sh
```

Opciones útiles:
- `--game-path /ruta/a/Blasphemous` — indicar la carpeta del juego manualmente.
- `--update-deps` — forzar la actualización de BepInEx y el Modding API.
- `--uninstall` — desinstalar CoopLocal conservando partidas, configuración y BepInEx.

**Opción de lanzamiento obligatoria en Steam (Linux / Steam Deck):**
- **Linux nativo (`Blasphemous.x86_64`):**
  1. Steam → **Blasphemous** → **Propiedades** → **Opciones de lanzamiento**
  2. Escribe:
     ```bash
     ./start_blas1_modded.sh %command%
     ```
- **Steam Play / Proton (`Blasphemous.exe`):**
  1. Steam → **Blasphemous** → **Propiedades** → **Opciones de lanzamiento**
  2. Escribe:
     ```bash
     WINEDLLOVERRIDES="winhttp=n,b" %command%
     ```

#### Opción B — Instalación manual (Linux / Steam Deck)
1. **Instala BepInEx (Modding Tools)** en `<CarpetaDelJuego>` (clic derecho en Blasphemous en Steam → *Administrar → Ver archivos locales*):
   - **Si usas Linux nativo** (existe `Blasphemous.x86_64`): descarga `linux64.zip` de <https://github.com/BrandenEK/Blasphemous.ModdingTools>, descomprímelo en `<CarpetaDelJuego>` y ejecuta:
     ```bash
     chmod +x "<CarpetaDelJuego>/start_blas1_modded.sh"
     ```
     Después pon `./start_blas1_modded.sh %command%` en las Opciones de lanzamiento de Steam.
   - **Si usas Proton** (existe `Blasphemous.exe`): descarga `win64.zip` de <https://github.com/BrandenEK/Blasphemous.ModdingTools>, descomprímelo en `<CarpetaDelJuego>` y pon `WINEDLLOVERRIDES="winhttp=n,b" %command%` en las Opciones de lanzamiento de Steam.
2. **Instala el Modding API:** descarga `ModdingAPI.zip` de <https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest> y descomprímelo dentro de `<CarpetaDelJuego>/Modding/` (debe existir `Modding/plugins/ModdingAPI.dll`).
3. **Instala CoopLocal:** copia **todo el contenido de `payload/`** desde `BlasphemousCoopLocal-1.0.0.zip` dentro de `<CarpetaDelJuego>/Modding/` para que queden `Modding/plugins/CoopLocal.dll`, `skulls/`, `skull_base.png` y `lightning_frames.png`.
4. Inicia el juego desde Steam.

---

### Configuración y herramientas por defecto (`Modding/config/CoopLocal.cfg`)
- Se crea automáticamente en el primer arranque. Para jugar normalmente deja `DebugMode = false` (las teclas y textos de depuración quedan desactivados).
- **Cambiar cámara (`F10`)** y **Cambiar teclado (`F9`)** están **activos por defecto** incluso con `DebugMode = false`, y también se pueden usar desde el menú de pausa cooperativo (`Tab` / `Start`).

### Desinstalar
Ejecuta `uninstall.bat` (script Windows), Aplicaciones instaladas (`Setup.exe`), `./install.sh --uninstall` (Linux), o borra manualmente `Modding/plugins/CoopLocal.dll`, `Modding/skulls/`, `Modding/skull_base.png` y `Modding/lightning_frames.png`. Se conservan tus partidas y `Modding/config/CoopLocal.cfg`.
