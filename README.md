# Blasphemous CoopLocal

**[English](#english)** · **[Español](#español)**

> Version: **v1.0.0** · Platforms: Windows, Linux / Steam Deck · Auto-language detection (`ES`, `EN`, `PT`, `FR`, `DE`, `IT`)

---

<a name="english"></a>
## 🇬🇧 English

A cooperative mod for **Blasphemous (1)** that lets **2 to 4 players** play together—either **locally** (multiple gamepads / keyboard) or **online via Steam P2P**. Inspired by BrandenEK's multiplayer mod.

### Screenshots
> *Screenshots from gameplay and the promotional video will be placed in `docs/screenshots/` once captured:*
> - Co-op Match Setup & Steam Lobby (`docs/screenshots/coop-setup.png`)
> - 2–4 Player Local & Online Gameplay (`docs/screenshots/coop-combat.png`)
> - Player Customization & Skins (`docs/screenshots/coop-customize.png`)
> - Elemental Mea Culpa Skill Tree & Hearts (`docs/screenshots/elemental-tree.png`)

### Quick Install

**Requirements (`Setup.exe` bundles and installs everything):** [BepInEx + Modding Tools](https://github.com/BrandenEK/Blasphemous.ModdingTools) and Blasphemous [Modding API](https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest).

1. Download from the [GitHub Releases](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/releases) page:
   - **`BlasphemousCoopLocal_Setup.exe`** (Windows): double-click, confirm your game folder (auto-detected), and install **everything** offline.
   - Or **`BlasphemousCoopLocal-<version>.zip`**: extract and run `install.bat` (Windows) or `./install.sh` (Linux / Steam Deck). These scripts download BepInEx and Modding API if missing.
2. Launch the game.

All players in an online session must run the **same mod version**. Manual instructions: [installer/INSTALL.md](installer/INSTALL.md).

### Features

**2 to 4 Player Co-op**
- Extra players (`P2`, `P3`, `P4`) with their own Penitent, health, fervour, inventory, skills, and shared camera.
- Each player can use **keyboard or gamepad**; controls can be rebound per player from their own pause menu.
- Individual pause menu per player with control and match settings.
- Dedicated **ranged attack** button for guest players.
- Per-player health & fervour HUDs, selectable skins, text colors, and custom names.

**Online Play (Steam P2P)**
- Host creates a lobby and shares a **Room Code**; others join from the **Join Room** menu (`U` on the save slot screen).
- Synchronizes enemies, bosses, damage, rewards, and Prie-Dieus.

**Elemental Mea Culpa**
- New Mea Culpa Hearts with elemental effects: **Venom, Bleeding, Lightning, and Curse**, each with 3 upgrade tiers.
- Custom Skill Tree branches with unique icons, threshold skull indicators, and combat VFX (lightning stuns/arcs, hit sparks, poison/bleed bursts).
- Per-player permanent stat upgrades.

**Quality of Life**
- **Automatic game language detection**: automatically adapts mod menus, Skill Tree nodes, and Mea Culpa Hearts to the game's active language (`ES`, `EN`, `PT`, `FR`, `DE`, `IT`).
- **In-game Auto-Updater**: checks stable GitHub Releases on the main menu (`Update` / `Later` / `Skip this version`) and installs after closing the game.
- Custom mod UI styling, text scaling (`F4`), HUD layout editor (`F7`), and menu layout editor (`F11`).

### How to Play

1. From the save-slot screen, open **Co-op Match Configuration** and choose the player count and input device (keyboard / gamepad / online) for each slot.
2. **Online play:** the host sets slots to **Online** (or opens the room mid-game via `Tab` / `Start + Back`); guests press **`U`** (or click the Join button) to enter the **Room Code** (press `Enter` to type, `Ctrl+V` to paste, then **Connect**).
3. Online guests customize their **name, color, skin, and input device** before joining (any player in controller mode is prompted to press a button on their gamepad to bind it).
4. **Individual Pause:** each guest (`P2–P4`) opens their own pause menu (`Start` / `I`) to rebind controls, switch the **Camera (`F10`)** or **Keyboard (`F9`)** player, or customize their look.
5. **Host Menu (`P1`):** `Tab` on keyboard, or `Start + Back` on gamepad, to open/close the Steam room mid-game, copy the room code, switch Camera/Keyboard, or rebind controls.
6. **`F9` & `F10` — Camera & Keyboard Changers (enabled by default):** `F9` swaps keyboard and gamepad between **local** players on that PC; `F10` cycles the camera target (All / P1 / P2 / P3 / P4). Both are always enabled even when `DebugMode = false`, and are also available in the co-op pause menu.

### Default Guest Controls (Keyboard)

| Action | Key | | Action | Key |
|---|---|---|---|---|
| Move | `W A S D` | | Attack | `K` |
| Jump | `Space` | | Dash | `Left Shift` |
| Parry | `J` | | Heal | `R` |
| Interact | `E` | | Prayer | `Q` |
| Ranged Attack | `U` | | Menu / Pause | `I` / `Esc` |

On gamepad: Attack `X`, Jump `A`, Dash `RT`, Parry `LB`, Heal `RB`, Interact `Y`, Prayer `LT`, Ranged `B`, Pause `Start`. Everything is rebindable from each player's pause menu.

### Configuration (`Modding/config/CoopLocal.cfg`)

| Key | Default | Description |
|---|---|---|
| `DebugMode` | `false` | Master switch for debug tools. When `false`, no debug hotkeys or overlays are active. |
| `UiEditors` | `true` | UI editors: `F4` (font size), `F7` (HUD), `F11` (menu position/scale). |
| `CameraChanger` | `true` | `F10`: cycle camera target (enabled by default even with `DebugMode = false`). |
| `AdminTools` | `true` | `F2` bosses, `F5` dummy, `F6` max fervour, `F8` debug menu, `F10+2/3/4` add/remove players. |
| `AutoUpdate` | `true` | Checks GitHub Releases at startup and offers in-game update installation on exit. |

### Uninstall
Run `uninstall.bat` (Windows) · `./install.sh --uninstall` (Linux) · or delete `Modding/plugins/CoopLocal.dll`, `Modding/skulls/`, `Modding/skull_base.png`, and `Modding/lightning_frames.png`. Your save files are not modified.

### Troubleshooting
- **Mod doesn't appear:** check that `Modding/plugins/CoopLocal.dll` exists and that Blasphemous Modding API loads cleanly.
- **Cannot join online:** both players need Steam running and the exact same mod version.
- **Something crashes/fails:** check `BepInEx/LogOutput.log` and `Modding/logs`, and open an [issue](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/issues).

### Build from Source

```bash
dotnet build Blasphemous.CoopLocal.csproj -c Release
dotnet test Tests/Blasphemous.CoopLocal.Tests.csproj
powershell -ExecutionPolicy Bypass -File installer/make-release.ps1 -Version 1.0.0
```

Source folders: `Mod/`, `Combat/`, `HUD/`, `MultiPlayer/`, and `Tests/`.

---

<a name="español"></a>
## 🇪🇸 Español

Mod cooperativo para **Blasphemous** (el primero) que permite jugar de **2 a 4 jugadores**, en local (varios mandos / teclado) o **en línea por Steam**. Inspirado en el mod multijugador de BrandenEK.

### Capturas
> *Las capturas extraídas del juego y del video promocional se añadirán en `docs/screenshots/` cuando esté listo:*
> - Configuración cooperativa y sala de Steam (`docs/screenshots/coop-setup.png`)
> - Combate cooperativo de 2 a 4 jugadores (`docs/screenshots/coop-combat.png`)
> - Personalización de jugadores y aspectos (`docs/screenshots/coop-customize.png`)
> - Árbol de Habilidades y Corazones Elementales (`docs/screenshots/elemental-tree.png`)

### Instalación rápida

**Requisitos (el `Setup.exe` ya los incluye e instala):** [BepInEx + Modding Tools](https://github.com/BrandenEK/Blasphemous.ModdingTools) y el [Modding API](https://github.com/BrandenEK/Blasphemous.ModdingAPI/releases/latest) de Blasphemous.

1. Descarga desde la página de [Releases en GitHub](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/releases):
   - **`BlasphemousCoopLocal_Setup.exe`** (Windows): doble clic, elige la carpeta del juego (se detecta sola) e instala **todo** sin necesidad de internet.
   - o **`BlasphemousCoopLocal-<versión>.zip`**: descomprime y ejecuta `install.bat` (Windows) o `./install.sh` (Linux / Steam Deck). Estos scripts descargan BepInEx y el Modding API si faltan.
2. Inicia el juego.

Todos los jugadores de una partida en línea deben tener **la misma versión** del mod. Instalación manual y detalles: [installer/INSTALL.md](installer/INSTALL.md).

### Qué trae el mod

**Cooperativo de 2 a 4 jugadores**
- Jugadores adicionales (`P2`, `P3`, `P4`) con su propio Penitente, vida, fervor, inventario, habilidades y cámara compartida.
- Cada jugador puede usar **teclado o mando**; los controles se reasignan por jugador desde su menú de pausa.
- Menú de pausa individual por jugador, con ajustes de controles y de partida.
- Botón dedicado de **ataque a distancia** para los jugadores invitados.
- HUD de vida y fervor para cada jugador, skins seleccionables, colores y nombre por jugador.

**Partidas en línea (Steam)**
- El anfitrión crea la partida (lobby) y comparte el **Código de Sala**; los demás se unen desde **Unirse** (`U` en la pantalla de ranuras).
- Sincronización de enemigos, jefes, daño, recompensas y Prie-Dieus.

**Mea Culpa elemental**
- Corazones Mea Culpa nuevos con efectos elementales: **veneno, sangrado, rayo y maldición**, con tres niveles de mejora cada uno.
- Árbol de habilidades propio con iconos nuevos, calaveras "umbral" por elemento y efectos visuales (aturdimiento eléctrico, chispas por golpe, explosiones de sangre y veneno).
- Mejoras permanentes de estadísticas por jugador.

**Calidad de vida**
- **Detección automática de idioma**: adapta automáticamente los menús del mod, nodos del Árbol de Habilidades y Corazones de Mea Culpa al idioma activo del juego (`ES`, `EN`, `PT`, `FR`, `DE`, `IT`).
- **Actualizador integrado**: comprueba Releases estables en GitHub desde el menú principal (`Actualizar` / `Más tarde` / `No avisar de esta versión`) e instala al cerrar el juego.
- Menús del mod con estilo visual propio, escalado de texto (`F4`), editor de HUD (`F7`) y editor de menús (`F11`).

### Cómo se juega

1. Desde la pantalla de ranuras de guardado abre la **configuración de partida** y elige el número de jugadores y el dispositivo (teclado / mando / online) de cada uno.
2. **En línea:** el anfitrión marca puestos como **En línea** (o abre la sala en plena partida con `Tab` / `Start + Back`); los demás pulsan **`U`** (o el botón de unirse) para introducir el **Código de sala** (`Enter` para escribir, `Ctrl+V` para pegar, y luego **Conectarse**).
3. Los puestos online eligen su **nombre, color, skin y dispositivo de control** antes de entrar (a cada jugador con mando se le pedirá pulsar un botón de su mando para asignarlo).
4. **Pausa individual:** cada jugador (`P2–P4`) abre su propio menú de pausa (`Start` / `I`) para reasignar controles, cambiar **Cámara (`F10`)** o **Teclado (`F9`)**, o editar su aspecto.
5. **Menú del anfitrión (`P1`):** `Tab` en teclado, o `Start + Back` en mando, para abrir/cerrar la sala online en plena partida, copiar el código, cambiar Cámara/Teclado o reasignar controles.
6. **`F9` y `F10` — Cámara y Teclado (activos por defecto):** `F9` intercambia el teclado y el mando entre los jugadores **locales** de esa PC; `F10` cambia el objetivo de la cámara (Todos / P1 / P2 / P3 / P4). Ambos funcionan siempre aunque `DebugMode = false`, y también están en el menú de pausa cooperativo.

### Controles por defecto de los jugadores invitados (teclado)

| Acción | Tecla | | Acción | Tecla |
|---|---|---|---|---|
| Mover | `W A S D` | | Ataque | `K` |
| Salto | `Espacio` | | Dash | `Shift izq.` |
| Parry | `J` | | Curar | `R` |
| Interactuar | `E` | | Oración | `Q` |
| Ataque a distancia | `U` | | Menú / Pausa | `I` / `Esc` |

En mando: Ataque `X`, Salto `A`, Dash `RT`, Parry `LB`, Curar `RB`, Interactuar `Y`, Oración `LT`, A distancia `B`, Pausa `Start`. Todo es reasignable desde el menú de pausa del jugador.

### Configuración (`Modding/config/CoopLocal.cfg`)

| Clave | Por defecto | Qué hace |
|---|---|---|
| `DebugMode` | `false` | Interruptor maestro de las herramientas de depuración. Apagado = no hay teclas ni textos de depuración. |
| `UiEditors` | `true` | Editores de interfaz: `F4` (tamaño de texto), `F7` (HUD), `F11` (posición/escala de menús). |
| `CameraChanger` | `true` | `F10`: cambia el objetivo de la cámara (activo por defecto incluso con `DebugMode = false`). |
| `AdminTools` | `true` | `F2` jefes, `F5` dummy, `F6` fervor máximo, `F8` menú debug, `F10+2/3/4` conectar/desconectar jugadores. |
| `AutoUpdate` | `true` | Al abrir el juego comprueba si hay una versión nueva en GitHub y te ofrece instalarla al cerrar el juego. |

### Desinstalar
`uninstall.bat` (Windows) · `./install.sh --uninstall` (Linux) · o borra `Modding/plugins/CoopLocal.dll`, `Modding/skulls/`, `Modding/skull_base.png` y `Modding/lightning_frames.png`. Tus partidas y ajustes no se modifican.

### Problemas frecuentes
- **El mod no aparece / no hay menú de coop:** comprueba que existe `Modding/plugins/CoopLocal.dll` y que el Modding de Blasphemous funciona sin este mod.
- **No puedo unirme en línea:** ambos jugadores necesitan Steam abierto y la misma versión del mod.
- **Algo falla:** revisa `BepInEx/LogOutput.log` y `Modding/logs` y abre un [issue](https://github.com/DavidAgr5421/Blasphemous.CoopLocal/issues) adjuntándolo.

### Compilar desde el código

```bash
dotnet build Blasphemous.CoopLocal.csproj -c Release
dotnet test Tests/Blasphemous.CoopLocal.Tests.csproj
powershell -ExecutionPolicy Bypass -File installer/make-release.ps1 -Version 1.0.0
```

Carpetas del código: `Mod/`, `Combat/`, `HUD/`, `MultiPlayer/` y `Tests/`.

---

### Créditos / Credits
Basado en la idea del mod multijugador de **BrandenEK**. Blasphemous es propiedad de The Game Kitchen; este es un proyecto de fans sin afiliación oficial.
