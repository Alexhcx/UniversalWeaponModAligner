# ATOM RPG — Universal Weapon Mod Aligner & Framework (1.2.3 + Harmony)

Ferramenta visual universal (Unity Editor) + Mod Runtime standalone (com **Harmony 2** embutido) para configurar acessórios de armas em **qualquer arma do ATOM RPG 1.2.3** — incluindo **Jogo Base (Vanilla)**, **DLC Plague Island** e **qualquer mod da Steam Workshop**.

---

## Recursos

1. **Universal (Vanilla + DLC + Qualquer Mod):**
   - Descobre automaticamente todas as armas e todos os acessórios (`WeaponModProto`) presentes nos bundles do jogo base (`game_entities`, `game_res`), DLC (`dlc_island.bundle`) e qualquer AssetBundle de mod adicionado.
   - Faz *merge* de sockets sem quebrar outros mods (funciona inclusive ao lado do `Phenomenon123Patch`, independente da ordem de carregamento).
2. **Controle Individual de Acessórios por Arma (via Harmony):**
   - Desligue acessórios específicos dentro de um grupo (ex.: manter a AK-47 no grupo `AssaultRifle`, mas permitir **apenas** uma mira específica no slot `Scope`).
   - Modo **Grupo + Exceções** (desmarcar para bloquear / marcar acessórios de outros grupos para liberar cross-group) ou **Somente Marcados (Whitelist estrita)** com botão de 1 clique **"Só o Preview Atual"**.
3. **Ajuste Fino (Offset) Individual por Acessório:**
   - Permite ajustar `ΔPos / ΔRot / ×Esc` especificamente para um acessório (ex.: `sight8x` um pouco mais baixo que `Collimator_1`) visualmente na Scene View via gizmo `OFFSET_*` ou campos numéricos.
4. **Malhas Masculina/Feminina + Malhas Escondidas (`hidden[]`):**
   - Auto-offset para malha feminina (`GenderLink`) com opção de override manual.
   - Seletor de malhas filhas da arma a esconder quando o slot está equipado (ex.: esconder mira de ferro ou coronha original).
5. **Zero Recompilação para Editar Armas (JSON):**
   - Exporte direto para `weapon_mods_config.json` (ou distribua múltiplos packs em `presets/*.json` ou `C:\Users\<usuario>\AppData\LocalLow\AtomTeam\Atom\Mods\weapon_mods_presets\*.json`).
   - `0Harmony.dll` é embutido dentro de `UniversalWeaponModFramework.dll`, então aparece apenas **1 mod** no menu do jogo.

---

## Estrutura do Projeto

- `Runtime/` — Código C# do mod runtime (`UniversalWeaponModConfig.cs`, `UniversalWeaponModPatcher.cs`, `UniversalWeaponModHarmony.cs`, `ModEntryPoint.cs`).
- `Editor/` — Janela do Unity Editor (`UniversalWeaponModAlignerWindow.cs`).
- `Libs/0Harmony.dll` — Lib.Harmony 2.2.2 (`net472`), embutida automaticamente no build.
- `build.ps1` — Script PowerShell para compilar `Release/UniversalWeaponModFramework.dll`.
- `Release/` — Pasta pronta para copiar para `C:\Users\<usuario>\AppData\LocalLow\AtomTeam\Atom\Mods\UniversalWeaponModFramework\` ou publicar na Workshop.

---

## Como Instalar o Aligner no Unity Modkit

1. Copie as pastas `Runtime/` (sem `ModEntryPoint.cs` se já existir outro no projeto, ou crie um projeto Modkit novo limpo!) e `Editor/` para `Assets/UniversalWeaponModAligner/` no seu Unity Modkit (e `Libs/0Harmony.dll` para `Assets/Plugins/`).
   - *Dica:* como `ModEntryPoint` está dentro do namespace `UniversalWeaponModFramework`, ele não conflita com outros scripts na compilação, mas para manter o projeto do `Phenomenon123Patch` separado, o ideal é usar um projeto Unity Modkit próprio para o Aligner (ou só copiar `UniversalWeaponModConfig.cs`, `UniversalWeaponModPatcher.cs` e `Editor/UniversalWeaponModAlignerWindow.cs` para o editor — eles nem precisam de `0Harmony.dll` no Unity Editor!).
2. No Unity Editor, abra: **`Game -> Universal Weapon Mod Aligner`**.
3. Aponte a pasta `AtomRPG_x64_Data`, adicione bundles de mods se quiser (ou clique em **Auto Workshop**) e clique em **Carregar Bundles & Abrir Preview 3D**.
4. Configure os slots, filtros individuais e offsets, e clique em **Exportar JSON** apontando para `C:\Users\<usuario>\AppData\LocalLow\AtomTeam\Atom\Mods\UniversalWeaponModFramework\weapon_mods_config.json` (caminho padrão já pré-preenchido automaticamente!).

---

## Como Compilar o Mod Standalone

Execute no PowerShell:
```powershell
.\build.ps1
```
O arquivo pronto aparecerá em `Release\UniversalWeaponModFramework.dll` junto com `Release\weapon_mods_config.json`.
