using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AncestorsLegacyTrainer
{
    static class NativeMethods
    {
        public const int PROCESS_VM_READ = 0x0010;
        public const int PROCESS_VM_WRITE = 0x0020;
        public const int PROCESS_VM_OPERATION = 0x0008;
        public const int PROCESS_QUERY_INFORMATION = 0x0400;

        public const uint MEM_COMMIT = 0x1000;
        public const uint MEM_RESERVE = 0x2000;
        public const uint MEM_RELEASE = 0x8000;
        public const uint PAGE_EXECUTE_READWRITE = 0x40;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out int lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int nSize, out int lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualProtectEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);
    }

    public class TrainerForm : Form
    {
        private const string TargetProcessName = "Anc-Win64-Shipping";
        private const uint RVA_FAncResourcesVtable = 0x02D02378;
        private const int Offset_UWorld_OwningGameInstance = 0x148;
        private const int Offset_UGameInstance_LocalPlayers = 0x40;
        private const int Offset_UPlayer_PlayerController = 0x38;
        private const int Offset_PlayerState_SquadLimit = 0x0B08;
        private const int Offset_PlayerState_ResVtable = 0x0DB0;
        private const int Offset_PlayerState_Res1 = 0x0DB8;
        private const int Offset_PlayerState_Res2 = 0x0DBC;
        private const int Offset_PlayerState_Res3 = 0x0DC0;
        private const int Offset_PC_PlayerData = 0x0968;
        private const int Offset_PlayerData_PlayerIndex = 0x0420;

        // AOB Patterns (verified unique in Anc-Win64-Shipping.exe UE4.17)
        private const string AOB_GWorld = "48 8B 1D ?? ?? ?? ?? 48 85 DB 74 ?? 41 B0 01 33 D2";
        private const string AOB_StartCooldown = "45 88 AE A8 00 00 00 45 84 ED 0F 84 44 03 00 00";
        private const string AOB_Cooldown = "48 83 EC 28 80 B9 A8 00 00 00 00 74 45 48 8B 81 E0 00 00 00";
        private const string AOB_BuildSpeed = "48 83 EC 28 80 B9 A1 04 00 00 00 74 12 E8 ?? ?? ?? ?? F3 0F 10 80 20 03 00 00";
        private const string AOB_Immortal = "48 8B CB E8 ?? ?? ?? ?? 84 C0 75 08 F3 0F 59 3D ?? ?? ?? ?? 80 BB A0 0B 00 00 00 41 0F 28 F0 F3 0F 5C F7";
        private const string AOB_Morale = "74 6E 80 B9 CC 07 00 00 00 75 61";

        private IntPtr _hProc = IntPtr.Zero;
        private int _pid = 0;
        private long _baseAddr = 0;
        private int _moduleSize = 0;

        // Resolved addresses
        private long _gWorldPtrAddr = 0;
        private long _startCooldownPatchAddr = 0;
        private long _cooldownPatchAddr = 0;
        private long _buildSpeedPatchAddr = 0;
        private long _immortalPatchAddr = 0;
        private long _moralePatchAddr = 0;

        // Code caves & shared slots
        private long _immortalCave = 0;
        private long _moraleCave = 0;
        private long _startCooldownCave = 0;
        private long _cooldownCave = 0;
        private long _buildSpeedCave = 0;
        private long _localPlayerIdxSlot = 0;
        private long _godModeSlot = 0;
        private long _oneHitKillSlot = 0;
        private long _moralePlayerIdxSlot = 0;
        private long _cdPlayerIdxSlot = 0;
        private long _cdGetPlayerIdxSlot = 0;

        // Original bytes for clean restore
        private byte[] _origStartCooldownBytes = null;
        private byte[] _origCooldownBytes = null;
        private byte[] _origBuildSpeedBytes = null;
        private byte[] _origImmortalBytes = null;
        private byte[] _origMoraleBytes = null;

        // UI Controls
        private Label _lblStatus;
        private Label _lblWood, _lblFood, _lblIron, _lblSquadLimit;
        private CheckBox _chkFreezeRes, _chkNoPopCap, _chkGodMode, _chkInstantBuild, _chkInstantCooldown, _chkFullMorale, _chkOneHitKill;
        private NumericUpDown _numCustomCap;
        private Button _btnWood1k, _btnFood1k, _btnIron1k, _btnAdd10k, _btnSet99k, _btnLaunch;
        private System.Windows.Forms.Timer _tickTimer;
        private bool[] _prevKeyState = new bool[7];
        private string _settingsPath;

        public TrainerForm()
        {
            _settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini");
            InitializeUI();
            LoadSettings();
            _tickTimer = new System.Windows.Forms.Timer();
            _tickTimer.Interval = 200;
            _tickTimer.Tick += OnTick;
            _tickTimer.Start();
        }

        private void InitializeUI()
        {
            Text = "Ancestors Legacy - Single-Player Trainer v2.0";
            Size = new Size(480, 565);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(24, 26, 32);
            ForeColor = Color.FromArgb(230, 232, 236);
            Font = new Font("Segoe UI", 9.5f);

            var lblTitle = new Label
            {
                Text = "ANCESTORS LEGACY TRAINER",
                Font = new Font("Segoe UI", 13f, FontStyle.Bold),
                ForeColor = Color.FromArgb(212, 175, 55),
                Location = new Point(18, 12),
                AutoSize = true
            };
            Controls.Add(lblTitle);

            _lblStatus = new Label
            {
                Text = "Status: Waiting for Anc-Win64-Shipping.exe...",
                ForeColor = Color.FromArgb(255, 180, 80),
                Location = new Point(20, 42),
                Size = new Size(320, 20)
            };
            Controls.Add(_lblStatus);

            _btnLaunch = new Button
            {
                Text = "Launch Steam",
                Location = new Point(345, 36),
                Size = new Size(105, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(42, 48, 60),
                ForeColor = Color.White
            };
            _btnLaunch.Click += (s, e) =>
            {
                try { Process.Start("steam://rungameid/620590"); }
                catch (Exception ex) { MessageBox.Show("Could not launch Steam: " + ex.Message); }
            };
            Controls.Add(_btnLaunch);

            // Resources Group
            var grpRes = new GroupBox
            {
                Text = "Resources (Wood / Food / Iron)",
                ForeColor = Color.FromArgb(180, 195, 215),
                Location = new Point(18, 72),
                Size = new Size(432, 155)
            };
            Controls.Add(grpRes);

            _lblWood = new Label { Text = "Wood: --", Location = new Point(14, 26), Size = new Size(130, 20), ForeColor = Color.White };
            _lblFood = new Label { Text = "Food: --", Location = new Point(152, 26), Size = new Size(130, 20), ForeColor = Color.White };
            _lblIron = new Label { Text = "Iron: --", Location = new Point(290, 26), Size = new Size(130, 20), ForeColor = Color.White };
            grpRes.Controls.AddRange(new Control[] { _lblWood, _lblFood, _lblIron });

            _btnWood1k = MakeBtn("+1k Wood", 14, 52, 126);
            _btnFood1k = MakeBtn("+1k Food", 152, 52, 126);
            _btnIron1k = MakeBtn("+1k Iron", 290, 52, 126);
            _btnWood1k.Click += (s, e) => ModifySingleResource(0, 1000f);
            _btnFood1k.Click += (s, e) => ModifySingleResource(1, 1000f);
            _btnIron1k.Click += (s, e) => ModifySingleResource(2, 1000f);
            grpRes.Controls.AddRange(new Control[] { _btnWood1k, _btnFood1k, _btnIron1k });

            _btnAdd10k = MakeBtn("+10,000 All", 14, 86, 196);
            _btnSet99k = MakeBtn("Set 99,999 All", 220, 86, 196);
            _btnAdd10k.Click += (s, e) => ModifyAllResources(10000f, false);
            _btnSet99k.Click += (s, e) => ModifyAllResources(99999f, true);
            grpRes.Controls.AddRange(new Control[] { _btnAdd10k, _btnSet99k });

            _chkFreezeRes = new CheckBox
            {
                Text = "[F1] Freeze Resources (Min 99,999)",
                Location = new Point(14, 122),
                Size = new Size(280, 24),
                ForeColor = Color.FromArgb(140, 230, 160)
            };
            _chkFreezeRes.CheckedChanged += (s, e) => SaveSettings();
            grpRes.Controls.Add(_chkFreezeRes);

            // Cheats Group
            var grpCheats = new GroupBox
            {
                Text = "Gameplay Cheats & Hotkeys (with Audio Feedback)",
                ForeColor = Color.FromArgb(180, 195, 215),
                Location = new Point(18, 236),
                Size = new Size(432, 250)
            };
            Controls.Add(grpCheats);

            _chkNoPopCap = new CheckBox { Text = "[F2] No Population Cap (Limit:", Location = new Point(14, 26), Size = new Size(210, 24) };
            _numCustomCap = new NumericUpDown
            {
                Minimum = 10,
                Maximum = 999,
                Value = 99,
                Location = new Point(226, 26),
                Size = new Size(60, 23),
                BackColor = Color.FromArgb(42, 48, 60),
                ForeColor = Color.White
            };
            _lblSquadLimit = new Label { Text = ")  Cap: --", Location = new Point(290, 28), Size = new Size(120, 20), ForeColor = Color.Silver };
            _chkNoPopCap.CheckedChanged += (s, e) => SaveSettings();
            _numCustomCap.ValueChanged += (s, e) => SaveSettings();

            _chkGodMode = new CheckBox { Text = "[F3] God Mode (Player Squads & Heroes)", Location = new Point(14, 58), Size = new Size(390, 24) };
            _chkInstantBuild = new CheckBox { Text = "[F4] Instant Construction & Recruitment", Location = new Point(14, 90), Size = new Size(390, 24) };
            _chkInstantCooldown = new CheckBox { Text = "[F5] Instant Ability Cooldowns", Location = new Point(14, 122), Size = new Size(390, 24) };
            _chkFullMorale = new CheckBox { Text = "[F6] Full Morale / No Rout (Player Squads)", Location = new Point(14, 154), Size = new Size(390, 24) };
            _chkOneHitKill = new CheckBox { Text = "[F7] One-Hit Kill (Enemy Squads)", Location = new Point(14, 186), Size = new Size(390, 24), ForeColor = Color.FromArgb(255, 140, 140) };

            _chkGodMode.CheckedChanged += (s, e) => { SyncCombatCave(); SaveSettings(); };
            _chkInstantBuild.CheckedChanged += (s, e) => { ToggleInstantBuild(_chkInstantBuild.Checked); SaveSettings(); };
            _chkInstantCooldown.CheckedChanged += (s, e) => { ToggleInstantCooldown(_chkInstantCooldown.Checked); SaveSettings(); };
            _chkFullMorale.CheckedChanged += (s, e) => { ToggleFullMorale(_chkFullMorale.Checked); SaveSettings(); };
            _chkOneHitKill.CheckedChanged += (s, e) => { SyncCombatCave(); SaveSettings(); };

            grpCheats.Controls.AddRange(new Control[] {
                _chkNoPopCap, _numCustomCap, _lblSquadLimit,
                _chkGodMode, _chkInstantBuild, _chkInstantCooldown, _chkFullMorale, _chkOneHitKill
            });

            var lblNote = new Label
            {
                Text = "Single-Player / Skirmish only. Patches restore cleanly on exit. Settings saved.",
                ForeColor = Color.Gray,
                Font = new Font("Segoe UI", 8.2f),
                Location = new Point(18, 496),
                AutoSize = true
            };
            Controls.Add(lblNote);

            FormClosing += (s, e) => { SaveSettings(); CleanupAndRestore(); };
        }

        private Button MakeBtn(string text, int x, int y, int w)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(46, 54, 68),
                ForeColor = Color.White
            };
        }

        private void SetMatchControlsEnabled(bool enabled)
        {
            _btnWood1k.Enabled = enabled;
            _btnFood1k.Enabled = enabled;
            _btnIron1k.Enabled = enabled;
            _btnAdd10k.Enabled = enabled;
            _btnSet99k.Enabled = enabled;
        }

        private void OnTick(object sender, EventArgs e)
        {
            PollHotkeys();

            if (_hProc == IntPtr.Zero || !IsProcessAlive())
            {
                Detach();
                TryAttach();
                return;
            }

            long ps = ResolvePlayerController();
            if (ps == 0)
            {
                _lblStatus.Text = string.Format("Attached (PID: {0}) - Waiting for match...", _pid);
                _lblStatus.ForeColor = Color.FromArgb(130, 200, 255);
                _lblWood.Text = "Wood: --";
                _lblFood.Text = "Food: --";
                _lblIron.Text = "Iron: --";
                _lblSquadLimit.Text = ")  Cap: --";
                SetMatchControlsEnabled(false);
                return;
            }

            _lblStatus.Text = string.Format("Attached (PID: {0}) - In Match!", _pid);
            _lblStatus.ForeColor = Color.FromArgb(100, 230, 130);
            SetMatchControlsEnabled(true);

            if (_chkFreezeRes.Checked)
            {
                for (int i = 0; i < 3; i++)
                {
                    float val = ReadFloat(ps + Offset_PlayerState_Res1 + i * 4);
                    if (val < 99999f)
                        WriteFloat(ps + Offset_PlayerState_Res1 + i * 4, 99999f);
                }
            }

            if (_chkNoPopCap.Checked)
            {
                int targetCap = (int)_numCustomCap.Value;
                int curCap = ReadInt32(ps + Offset_PlayerState_SquadLimit);
                if (curCap != targetCap)
                    WriteInt32(ps + Offset_PlayerState_SquadLimit, targetCap);
            }

            // Keep PlayerIndex synced in caves
            long pData = ReadInt64(ps + Offset_PC_PlayerData);
            if (pData > 0x100000)
            {
                int pIdx = ReadInt32(pData + Offset_PlayerData_PlayerIndex);
                if (_localPlayerIdxSlot != 0) WriteInt32(_localPlayerIdxSlot, pIdx);
                if (_moralePlayerIdxSlot != 0) WriteInt32(_moralePlayerIdxSlot, pIdx);
                if (_cdPlayerIdxSlot != 0) WriteInt32(_cdPlayerIdxSlot, pIdx);
                if (_cdGetPlayerIdxSlot != 0) WriteInt32(_cdGetPlayerIdxSlot, pIdx);
            }

            float r1 = ReadFloat(ps + Offset_PlayerState_Res1);
            float r2 = ReadFloat(ps + Offset_PlayerState_Res2);
            float r3 = ReadFloat(ps + Offset_PlayerState_Res3);
            int cap = ReadInt32(ps + Offset_PlayerState_SquadLimit);

            _lblWood.Text = string.Format("Wood: {0:N0}", r1);
            _lblFood.Text = string.Format("Food: {0:N0}", r2);
            _lblIron.Text = string.Format("Iron: {0:N0}", r3);
            _lblSquadLimit.Text = string.Format(")  Cap: {0}", cap);
        }

        private void PollHotkeys()
        {
            int[] vkeys = { 0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76 }; // F1..F7
            CheckBox[] boxes = { _chkFreezeRes, _chkNoPopCap, _chkGodMode, _chkInstantBuild, _chkInstantCooldown, _chkFullMorale, _chkOneHitKill };
            for (int i = 0; i < vkeys.Length; i++)
            {
                bool down = (NativeMethods.GetAsyncKeyState(vkeys[i]) & 0x8000) != 0;
                if (down && !_prevKeyState[i])
                {
                    boxes[i].Checked = !boxes[i].Checked;
                    bool on = boxes[i].Checked;
                    Task.Run(() => { try { Console.Beep(on ? 880 : 440, 90); } catch { } });
                }
                _prevKeyState[i] = down;
            }
        }

        private bool IsProcessAlive()
        {
            try { return !Process.GetProcessById(_pid).HasExited; }
            catch { return false; }
        }

        private void TryAttach()
        {
            var procs = Process.GetProcessesByName(TargetProcessName);
            if (procs.Length == 0) return;

            var p = procs[0];
            _pid = p.Id;
            _hProc = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_VM_READ | NativeMethods.PROCESS_VM_WRITE |
                NativeMethods.PROCESS_VM_OPERATION | NativeMethods.PROCESS_QUERY_INFORMATION,
                false, _pid);

            if (_hProc == IntPtr.Zero)
            {
                _lblStatus.Text = "Access Denied! Run Trainer as Administrator.";
                _lblStatus.ForeColor = Color.FromArgb(255, 90, 90);
                _pid = 0;
                return;
            }

            try
            {
                _baseAddr = p.MainModule.BaseAddress.ToInt64();
                _moduleSize = p.MainModule.ModuleMemorySize;
            }
            catch
            {
                Detach();
                return;
            }

            int scanSize = Math.Min(_moduleSize, 0x02D00000);
            byte[] mem = new byte[scanSize];
            int read;
            if (!NativeMethods.ReadProcessMemory(_hProc, new IntPtr(_baseAddr), mem, scanSize, out read) || read < 0x10000)
            {
                Detach();
                return;
            }

            long gwInstr = FindAOB(mem, read, AOB_GWorld);
            if (gwInstr > 0)
            {
                int disp = BitConverter.ToInt32(mem, (int)gwInstr + 3);
                _gWorldPtrAddr = _baseAddr + gwInstr + 7 + disp;
            }

            long scdOff = FindAOB(mem, read, AOB_StartCooldown);
            if (scdOff > 0)
            {
                _startCooldownPatchAddr = _baseAddr + scdOff;
                _origStartCooldownBytes = ReadBytes(_startCooldownPatchAddr, 10);
            }

            long cdOff = FindAOB(mem, read, AOB_Cooldown);
            if (cdOff > 0)
            {
                _cooldownPatchAddr = _baseAddr + cdOff + 4; // 80 B9 A8 00 00 00 00 (7 bytes)
                _origCooldownBytes = ReadBytes(_cooldownPatchAddr, 7);
            }

            long bsOff = FindAOB(mem, read, AOB_BuildSpeed);
            if (bsOff > 0)
            {
                _buildSpeedPatchAddr = _baseAddr + bsOff + 0x1F; // F3 0F 10 05 ?? ?? ?? ?? (8 bytes)
                _origBuildSpeedBytes = ReadBytes(_buildSpeedPatchAddr, 8);
            }

            long imOff = FindAOB(mem, read, AOB_Immortal);
            if (imOff > 0)
            {
                _immortalPatchAddr = _baseAddr + imOff + 27;
                _origImmortalBytes = ReadBytes(_immortalPatchAddr, 8);
            }

            long moOff = FindAOB(mem, read, AOB_Morale);
            if (moOff > 0)
            {
                _moralePatchAddr = _baseAddr + moOff + 2; // 80 B9 CC 07 00 00 00 (7 bytes)
                _origMoraleBytes = ReadBytes(_moralePatchAddr, 7);
            }

            SyncCombatCave();
            if (_chkInstantBuild.Checked) ToggleInstantBuild(true);
            if (_chkInstantCooldown.Checked) ToggleInstantCooldown(true);
            if (_chkFullMorale.Checked) ToggleFullMorale(true);
        }

        private void Detach()
        {
            if (_hProc != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(_hProc);
                _hProc = IntPtr.Zero;
            }
            _pid = 0;
            _baseAddr = 0;
            _gWorldPtrAddr = 0;
            _startCooldownPatchAddr = 0;
            _cooldownPatchAddr = 0;
            _buildSpeedPatchAddr = 0;
            _immortalPatchAddr = 0;
            _moralePatchAddr = 0;
            _immortalCave = 0;
            _moraleCave = 0;
            _startCooldownCave = 0;
            _cooldownCave = 0;
            _buildSpeedCave = 0;
            _localPlayerIdxSlot = 0;
            _godModeSlot = 0;
            _oneHitKillSlot = 0;
            _moralePlayerIdxSlot = 0;
            _cdPlayerIdxSlot = 0;
            _cdGetPlayerIdxSlot = 0;
            _lblStatus.Text = "Status: Waiting for Anc-Win64-Shipping.exe...";
            _lblStatus.ForeColor = Color.FromArgb(255, 180, 80);
            SetMatchControlsEnabled(false);
        }

        private long ResolvePlayerController()
        {
            if (_gWorldPtrAddr == 0) return 0;
            long world = ReadInt64(_gWorldPtrAddr);
            if (world == 0) return 0;
            long gameInst = ReadInt64(world + Offset_UWorld_OwningGameInstance);
            if (gameInst == 0) return 0;
            long localPlayersData = ReadInt64(gameInst + Offset_UGameInstance_LocalPlayers);
            int localPlayersCount = ReadInt32(gameInst + Offset_UGameInstance_LocalPlayers + 8);
            if (localPlayersData == 0 || localPlayersCount <= 0) return 0;
            long localPlayer = ReadInt64(localPlayersData);
            if (localPlayer == 0) return 0;
            long pc = ReadInt64(localPlayer + Offset_UPlayer_PlayerController);
            if (pc == 0) return 0;

            long expectedResVtable = _baseAddr + RVA_FAncResourcesVtable;
            if (ReadInt64(pc + Offset_PlayerState_ResVtable) == expectedResVtable)
                return pc;
            return 0;
        }

        private void ModifySingleResource(int index, float delta)
        {
            long pc = ResolvePlayerController();
            if (pc == 0) return;
            long addr = pc + Offset_PlayerState_Res1 + index * 4;
            WriteFloat(addr, ReadFloat(addr) + delta);
        }

        private void ModifyAllResources(float amount, bool setExact)
        {
            long pc = ResolvePlayerController();
            if (pc == 0) return;
            for (int i = 0; i < 3; i++)
            {
                long addr = pc + Offset_PlayerState_Res1 + i * 4;
                float cur = ReadFloat(addr);
                WriteFloat(addr, setExact ? amount : (cur + amount));
            }
        }

        private int GetCurrentPlayerIndex()
        {
            long pc = ResolvePlayerController();
            if (pc != 0)
            {
                long pData = ReadInt64(pc + Offset_PC_PlayerData);
                if (pData > 0x100000) return ReadInt32(pData + Offset_PlayerData_PlayerIndex);
            }
            return 0;
        }

        private void ToggleInstantCooldown(bool enable)
        {
            if (_hProc == IntPtr.Zero) return;
            if (_startCooldownPatchAddr != 0 && _origStartCooldownBytes != null)
            {
                if (enable)
                {
                    if (_startCooldownCave == 0)
                        _startCooldownCave = AllocNear(_startCooldownPatchAddr, 128);
                    if (_startCooldownCave != 0)
                    {
                        _cdPlayerIdxSlot = _startCooldownCave + 96;
                        WriteInt32(_cdPlayerIdxSlot, GetCurrentPlayerIndex());

                        var code = new List<byte>();
                        code.AddRange(new byte[] { 0x49, 0x8B, 0x86, 0xB0, 0x00, 0x00, 0x00 }); // mov rax, [r14+0B0h]
                        code.AddRange(new byte[] { 0x48, 0x85, 0xC0 });                         // test rax, rax
                        code.AddRange(new byte[] { 0x74, 0x25 });                               // jz +37 (orig)
                        code.AddRange(new byte[] { 0x48, 0x8B, 0x90, 0x10, 0x04, 0x00, 0x00 }); // mov rdx, [rax+410h]
                        code.AddRange(new byte[] { 0x48, 0x85, 0xD2 });                         // test rdx, rdx
                        code.AddRange(new byte[] { 0x74, 0x08 });                               // jz +8 (fallback)
                        code.AddRange(new byte[] { 0x8B, 0x82, 0x20, 0x04, 0x00, 0x00 });       // mov eax, [rdx+420h]
                        code.AddRange(new byte[] { 0xEB, 0x06 });                               // jmp +6 (check_idx)
                        code.AddRange(new byte[] { 0x8B, 0x80, 0x18, 0x04, 0x00, 0x00 });       // mov eax, [rax+418h]
                        int dispToIdx = (int)(_cdPlayerIdxSlot - (_startCooldownCave + code.Count + 6));
                        code.AddRange(new byte[] { 0x3B, 0x05 });
                        code.AddRange(BitConverter.GetBytes(dispToIdx));
                        code.AddRange(new byte[] { 0x75, 0x03 });                               // jne +3 (orig)
                        code.AddRange(new byte[] { 0x45, 0x31, 0xED });                         // xor r13d, r13d
                        // orig:
                        code.AddRange(new byte[] { 0x45, 0x88, 0xAE, 0xA8, 0x00, 0x00, 0x00 }); // mov [r14+0A8h], r13b
                        code.AddRange(new byte[] { 0x45, 0x84, 0xED });                         // test r13b, r13b
                        int jmpBackRel = (int)((_startCooldownPatchAddr + 10) - (_startCooldownCave + code.Count + 5));
                        code.Add(0xE9);
                        code.AddRange(BitConverter.GetBytes(jmpBackRel));
                        WriteBytes(_startCooldownCave, code.ToArray());

                        int jmpToCaveRel = (int)(_startCooldownCave - (_startCooldownPatchAddr + 5));
                        var patch = new List<byte> { 0xE9 };
                        patch.AddRange(BitConverter.GetBytes(jmpToCaveRel));
                        patch.AddRange(new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90 });
                        PatchBytes(_startCooldownPatchAddr, patch.ToArray());
                    }
                }
                else
                {
                    PatchBytes(_startCooldownPatchAddr, _origStartCooldownBytes);
                }
            }

            if (_cooldownPatchAddr != 0 && _origCooldownBytes != null)
            {
                if (enable)
                {
                    if (_cooldownCave == 0)
                        _cooldownCave = AllocNear(_cooldownPatchAddr, 128);
                    if (_cooldownCave != 0)
                    {
                        _cdGetPlayerIdxSlot = _cooldownCave + 96;
                        WriteInt32(_cdGetPlayerIdxSlot, GetCurrentPlayerIndex());

                        // rcx is UAncSkillCooldown*, [rcx+0B0h] is AAncSquad*
                        // If PlayerIndex == slot: xor eax, eax (sets ZF=1 so `je` at +7 returns 0.0f!), else cmp byte [rcx+0A8h], 0
                        var code = new List<byte>();
                        code.AddRange(new byte[] { 0x48, 0x8B, 0x81, 0xB0, 0x00, 0x00, 0x00 }); // mov rax, [rcx+0B0h]
                        code.AddRange(new byte[] { 0x48, 0x85, 0xC0 });                         // test rax, rax
                        code.AddRange(new byte[] { 0x74, 0x26 });                               // jz +38 (orig)
                        code.AddRange(new byte[] { 0x48, 0x8B, 0x90, 0x10, 0x04, 0x00, 0x00 }); // mov rdx, [rax+410h]
                        code.AddRange(new byte[] { 0x48, 0x85, 0xD2 });                         // test rdx, rdx
                        code.AddRange(new byte[] { 0x74, 0x08 });                               // jz +8 (fallback)
                        code.AddRange(new byte[] { 0x8B, 0x82, 0x20, 0x04, 0x00, 0x00 });       // mov eax, [rdx+420h]
                        code.AddRange(new byte[] { 0xEB, 0x06 });                               // jmp +6 (check_idx)
                        code.AddRange(new byte[] { 0x8B, 0x80, 0x18, 0x04, 0x00, 0x00 });       // mov eax, [rax+418h]
                        int dispToIdx = (int)(_cdGetPlayerIdxSlot - (_cooldownCave + code.Count + 6));
                        code.AddRange(new byte[] { 0x3B, 0x05 });
                        code.AddRange(BitConverter.GetBytes(dispToIdx));
                        code.AddRange(new byte[] { 0x75, 0x04 });                               // jne +4 (orig)
                        code.AddRange(new byte[] { 0x31, 0xC0 });                               // xor eax, eax (ZF=1!)
                        code.AddRange(new byte[] { 0xEB, 0x07 });                               // jmp +7 (after orig)
                        // orig:
                        code.AddRange(new byte[] { 0x80, 0xB9, 0xA8, 0x00, 0x00, 0x00, 0x00 }); // cmp byte ptr [rcx+0A8h], 0
                        int jmpBackRel = (int)((_cooldownPatchAddr + 7) - (_cooldownCave + code.Count + 5));
                        code.Add(0xE9);
                        code.AddRange(BitConverter.GetBytes(jmpBackRel));
                        WriteBytes(_cooldownCave, code.ToArray());

                        int jmpToCaveRel = (int)(_cooldownCave - (_cooldownPatchAddr + 5));
                        var patch = new List<byte> { 0xE9 };
                        patch.AddRange(BitConverter.GetBytes(jmpToCaveRel));
                        patch.AddRange(new byte[] { 0x90, 0x90 });
                        PatchBytes(_cooldownPatchAddr, patch.ToArray());
                    }
                }
                else
                {
                    PatchBytes(_cooldownPatchAddr, _origCooldownBytes);
                }
            }
        }

        private void ToggleInstantBuild(bool enable)
        {
            if (_hProc == IntPtr.Zero || _buildSpeedPatchAddr == 0 || _origBuildSpeedBytes == null) return;
            if (enable)
            {
                if (_buildSpeedCave == 0)
                    _buildSpeedCave = AllocNear(_buildSpeedPatchAddr, 64);
                if (_buildSpeedCave == 0) return;

                // Only reached when [rcx+4A1h] == 0 (Human Player in GetHandicapBuildSpeed)
                // Return 1000.0f (0x447A0000) instead of 1.0f!
                long floatSlot = _buildSpeedCave + 32;
                WriteFloat(floatSlot, 1000.0f);

                var code = new List<byte>();
                int dispToFloat = (int)(floatSlot - (_buildSpeedCave + 8));
                code.AddRange(new byte[] { 0xF3, 0x0F, 0x10, 0x05 }); // movss xmm0, [rip+floatSlot]
                code.AddRange(BitConverter.GetBytes(dispToFloat));
                int jmpBackRel = (int)((_buildSpeedPatchAddr + 8) - (_buildSpeedCave + code.Count + 5));
                code.Add(0xE9);
                code.AddRange(BitConverter.GetBytes(jmpBackRel));
                WriteBytes(_buildSpeedCave, code.ToArray());

                int jmpToCaveRel = (int)(_buildSpeedCave - (_buildSpeedPatchAddr + 5));
                var patch = new List<byte> { 0xE9 };
                patch.AddRange(BitConverter.GetBytes(jmpToCaveRel));
                patch.AddRange(new byte[] { 0x90, 0x90, 0x90 });
                PatchBytes(_buildSpeedPatchAddr, patch.ToArray());
            }
            else
            {
                PatchBytes(_buildSpeedPatchAddr, _origBuildSpeedBytes);
            }
        }

        private void SyncCombatCave()
        {
            if (_hProc == IntPtr.Zero || _immortalPatchAddr == 0 || _origImmortalBytes == null) return;
            bool needHook = _chkGodMode.Checked || _chkOneHitKill.Checked;

            if (!needHook)
            {
                PatchBytes(_immortalPatchAddr, _origImmortalBytes);
                return;
            }

            if (_immortalCave == 0)
                _immortalCave = AllocNear(_immortalPatchAddr, 128);
            if (_immortalCave == 0) return;

            _localPlayerIdxSlot = _immortalCave + 96;
            _godModeSlot = _immortalCave + 100;
            _oneHitKillSlot = _immortalCave + 104;

            long pc = ResolvePlayerController();
            int pIdx = 0;
            if (pc != 0)
            {
                long pData = ReadInt64(pc + Offset_PC_PlayerData);
                if (pData > 0x100000) pIdx = ReadInt32(pData + Offset_PlayerData_PlayerIndex);
            }
            WriteInt32(_localPlayerIdxSlot, pIdx);
            WriteInt32(_godModeSlot, _chkGodMode.Checked ? 1 : 0);
            WriteInt32(_oneHitKillSlot, _chkOneHitKill.Checked ? 1 : 0);

            var code = new List<byte>();
            code.AddRange(new byte[] { 0x48, 0x8B, 0x83, 0x10, 0x04, 0x00, 0x00 }); // mov rax, [rbx+410h]
            code.AddRange(new byte[] { 0x48, 0x85, 0xC0 });                         // test rax, rax
            code.AddRange(new byte[] { 0x74, 0x08 });                               // jz +8 (fallback)
            code.AddRange(new byte[] { 0x8B, 0x80, 0x20, 0x04, 0x00, 0x00 });       // mov eax, [rax+420h]
            code.AddRange(new byte[] { 0xEB, 0x06 });                               // jmp +6 (check_idx)
            code.AddRange(new byte[] { 0x8B, 0x83, 0x18, 0x04, 0x00, 0x00 });       // mov eax, [rbx+418h]

            int dispToIdx = (int)(_localPlayerIdxSlot - (_immortalCave + code.Count + 6));
            code.AddRange(new byte[] { 0x3B, 0x05 });
            code.AddRange(BitConverter.GetBytes(dispToIdx));
            code.AddRange(new byte[] { 0x75, 0x0E });                               // jne +14 (is_enemy)

            // is_player:
            int dispToGod = (int)(_godModeSlot - (_immortalCave + code.Count + 7));
            code.AddRange(new byte[] { 0x83, 0x3D });
            code.AddRange(BitConverter.GetBytes(dispToGod));
            code.Add(0x00);                                                         // cmp dword [godSlot], 0
            code.AddRange(new byte[] { 0x74, 0x12 });                               // je +18 (orig)
            code.AddRange(new byte[] { 0x0F, 0x57, 0xFF });                         // xorps xmm7, xmm7
            code.AddRange(new byte[] { 0xEB, 0x0D });                               // jmp +13 (orig)

            // is_enemy:
            int dispToOhk = (int)(_oneHitKillSlot - (_immortalCave + code.Count + 7));
            code.AddRange(new byte[] { 0x83, 0x3D });
            code.AddRange(BitConverter.GetBytes(dispToOhk));
            code.Add(0x00);                                                         // cmp dword [ohkSlot], 0
            code.AddRange(new byte[] { 0x74, 0x04 });                               // je +4 (orig)
            code.AddRange(new byte[] { 0x41, 0x0F, 0x28, 0xF8 });                   // movaps xmm7, xmm8

            // orig:
            code.AddRange(new byte[] { 0x80, 0xBB, 0xA0, 0x0B, 0x00, 0x00, 0x00 }); // cmp byte ptr [rbx+0BA0h], 0
            code.AddRange(new byte[] { 0x41, 0x0F, 0x28, 0xF0, 0xF3, 0x0F, 0x5C, 0xF7 }); // movaps xmm6,xmm8; subss xmm6,xmm7
            int jmpBackRel = (int)((_immortalPatchAddr + 8) - (_immortalCave + code.Count + 5));
            code.Add(0xE9);
            code.AddRange(BitConverter.GetBytes(jmpBackRel));
            WriteBytes(_immortalCave, code.ToArray());

            int jmpToCaveRel = (int)(_immortalCave - (_immortalPatchAddr + 5));
            var patch = new List<byte> { 0xE9 };
            patch.AddRange(BitConverter.GetBytes(jmpToCaveRel));
            patch.AddRange(new byte[] { 0x90, 0x90, 0x90 });
            PatchBytes(_immortalPatchAddr, patch.ToArray());
        }

        private void ToggleFullMorale(bool enable)
        {
            if (_hProc == IntPtr.Zero || _moralePatchAddr == 0 || _origMoraleBytes == null) return;
            if (enable)
            {
                if (_moraleCave == 0)
                    _moraleCave = AllocNear(_moralePatchAddr, 128);
                if (_moraleCave == 0) return;

                _moralePlayerIdxSlot = _moraleCave + 96;
                long pc = ResolvePlayerController();
                int pIdx = 0;
                if (pc != 0)
                {
                    long pData = ReadInt64(pc + Offset_PC_PlayerData);
                    if (pData > 0x100000) pIdx = ReadInt32(pData + Offset_PlayerData_PlayerIndex);
                }
                WriteInt32(_moralePlayerIdxSlot, pIdx);

                var code = new List<byte>();
                code.AddRange(new byte[] { 0x48, 0x8B, 0x81, 0x10, 0x04, 0x00, 0x00 }); // mov rax, [rcx+410h]
                code.AddRange(new byte[] { 0x48, 0x85, 0xC0 });                         // test rax, rax
                code.AddRange(new byte[] { 0x74, 0x08 });                               // jz +8 (fallback)
                code.AddRange(new byte[] { 0x8B, 0x80, 0x20, 0x04, 0x00, 0x00 });       // mov eax, [rax+420h]
                code.AddRange(new byte[] { 0xEB, 0x06 });                               // jmp +6 (check_idx)
                code.AddRange(new byte[] { 0x8B, 0x81, 0x18, 0x04, 0x00, 0x00 });       // mov eax, [rcx+418h]

                int dispToIdx = (int)(_moralePlayerIdxSlot - (_moraleCave + code.Count + 6));
                code.AddRange(new byte[] { 0x3B, 0x05 });
                code.AddRange(BitConverter.GetBytes(dispToIdx));
                code.AddRange(new byte[] { 0x75, 0x10 });                               // jne +16 (orig)
                code.AddRange(new byte[] { 0x80, 0xB9, 0xCC, 0x07, 0x00, 0x00, 0x00 }); // cmp byte [rcx+7CCh], 0
                code.AddRange(new byte[] { 0x75, 0x07 });                               // jne +7 (orig)
                code.AddRange(new byte[] { 0xC6, 0x81, 0xCC, 0x07, 0x00, 0x00, 0x01 }); // mov byte [rcx+7CCh], 1
                // orig:
                code.AddRange(new byte[] { 0x80, 0xB9, 0xCC, 0x07, 0x00, 0x00, 0x00 }); // cmp byte [rcx+7CCh], 0
                int jmpBackRel = (int)((_moralePatchAddr + 7) - (_moraleCave + code.Count + 5));
                code.Add(0xE9);
                code.AddRange(BitConverter.GetBytes(jmpBackRel));
                WriteBytes(_moraleCave, code.ToArray());

                int jmpToCaveRel = (int)(_moraleCave - (_moralePatchAddr + 5));
                var patch = new List<byte> { 0xE9 };
                patch.AddRange(BitConverter.GetBytes(jmpToCaveRel));
                patch.AddRange(new byte[] { 0x90, 0x90 });
                PatchBytes(_moralePatchAddr, patch.ToArray());
            }
            else
            {
                PatchBytes(_moralePatchAddr, _origMoraleBytes);
            }
        }

        private void CleanupAndRestore()
        {
            if (_hProc != IntPtr.Zero && IsProcessAlive())
            {
                ToggleInstantCooldown(false);
                ToggleInstantBuild(false);
                ToggleFullMorale(false);
                if (_immortalPatchAddr != 0 && _origImmortalBytes != null)
                    PatchBytes(_immortalPatchAddr, _origImmortalBytes);
                if (_immortalCave != 0) NativeMethods.VirtualFreeEx(_hProc, new IntPtr(_immortalCave), UIntPtr.Zero, NativeMethods.MEM_RELEASE);
                if (_moraleCave != 0) NativeMethods.VirtualFreeEx(_hProc, new IntPtr(_moraleCave), UIntPtr.Zero, NativeMethods.MEM_RELEASE);
                if (_startCooldownCave != 0) NativeMethods.VirtualFreeEx(_hProc, new IntPtr(_startCooldownCave), UIntPtr.Zero, NativeMethods.MEM_RELEASE);
                if (_cooldownCave != 0) NativeMethods.VirtualFreeEx(_hProc, new IntPtr(_cooldownCave), UIntPtr.Zero, NativeMethods.MEM_RELEASE);
                if (_buildSpeedCave != 0) NativeMethods.VirtualFreeEx(_hProc, new IntPtr(_buildSpeedCave), UIntPtr.Zero, NativeMethods.MEM_RELEASE);
            }
            Detach();
        }

        private void SaveSettings()
        {
            try
            {
                var lines = new[]
                {
                    "FreezeRes=" + _chkFreezeRes.Checked,
                    "NoPopCap=" + _chkNoPopCap.Checked,
                    "CustomCap=" + _numCustomCap.Value,
                    "GodMode=" + _chkGodMode.Checked,
                    "InstantBuild=" + _chkInstantBuild.Checked,
                    "InstantCooldown=" + _chkInstantCooldown.Checked,
                    "FullMorale=" + _chkFullMorale.Checked,
                    "OneHitKill=" + _chkOneHitKill.Checked
                };
                File.WriteAllLines(_settingsPath, lines);
            }
            catch { }
        }

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(_settingsPath)) return;
                foreach (var line in File.ReadAllLines(_settingsPath))
                {
                    var parts = line.Split('=');
                    if (parts.Length != 2) continue;
                    bool b; decimal d;
                    switch (parts[0])
                    {
                        case "FreezeRes": if (bool.TryParse(parts[1], out b)) _chkFreezeRes.Checked = b; break;
                        case "NoPopCap": if (bool.TryParse(parts[1], out b)) _chkNoPopCap.Checked = b; break;
                        case "CustomCap": if (decimal.TryParse(parts[1], out d) && d >= _numCustomCap.Minimum && d <= _numCustomCap.Maximum) _numCustomCap.Value = d; break;
                        case "GodMode": if (bool.TryParse(parts[1], out b)) _chkGodMode.Checked = b; break;
                        case "InstantBuild": if (bool.TryParse(parts[1], out b)) _chkInstantBuild.Checked = b; break;
                        case "InstantCooldown": if (bool.TryParse(parts[1], out b)) _chkInstantCooldown.Checked = b; break;
                        case "FullMorale": if (bool.TryParse(parts[1], out b)) _chkFullMorale.Checked = b; break;
                        case "OneHitKill": if (bool.TryParse(parts[1], out b)) _chkOneHitKill.Checked = b; break;
                    }
                }
            }
            catch { }
        }

        private long AllocNear(long target, int size)
        {
            for (long delta = 0x10000; delta < 0x40000000; delta += 0x10000)
            {
                IntPtr p = NativeMethods.VirtualAllocEx(_hProc, new IntPtr(target + delta), new UIntPtr((uint)size),
                    NativeMethods.MEM_COMMIT | NativeMethods.MEM_RESERVE, NativeMethods.PAGE_EXECUTE_READWRITE);
                if (p != IntPtr.Zero) return p.ToInt64();
            }
            return 0;
        }

        private void PatchBytes(long addr, byte[] bytes)
        {
            uint oldProt;
            NativeMethods.VirtualProtectEx(_hProc, new IntPtr(addr), new UIntPtr((uint)bytes.Length), NativeMethods.PAGE_EXECUTE_READWRITE, out oldProt);
            WriteBytes(addr, bytes);
            NativeMethods.VirtualProtectEx(_hProc, new IntPtr(addr), new UIntPtr((uint)bytes.Length), oldProt, out oldProt);
        }

        private List<long> FindAllAOB(byte[] mem, int len, string pattern)
        {
            var results = new List<long>();
            string[] parts = pattern.Split(' ');
            byte[] pat = new byte[parts.Length];
            bool[] mask = new bool[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "??") mask[i] = false;
                else { mask[i] = true; pat[i] = Convert.ToByte(parts[i], 16); }
            }
            for (int i = 0; i < len - pat.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < pat.Length; j++)
                    if (mask[j] && mem[i + j] != pat[j]) { ok = false; break; }
                if (ok) results.Add(i);
            }
            return results;
        }

        private long FindAOB(byte[] mem, int len, string pattern)
        {
            string[] parts = pattern.Split(' ');
            byte[] pat = new byte[parts.Length];
            bool[] mask = new bool[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i] == "??") mask[i] = false;
                else { mask[i] = true; pat[i] = Convert.ToByte(parts[i], 16); }
            }
            for (int i = 0; i < len - pat.Length; i++)
            {
                bool ok = true;
                for (int j = 0; j < pat.Length; j++)
                    if (mask[j] && mem[i + j] != pat[j]) { ok = false; break; }
                if (ok) return i;
            }
            return -1;
        }

        private byte[] ReadBytes(long addr, int size)
        {
            byte[] buf = new byte[size];
            int read;
            NativeMethods.ReadProcessMemory(_hProc, new IntPtr(addr), buf, size, out read);
            return buf;
        }

        private void WriteBytes(long addr, byte[] data)
        {
            int written;
            NativeMethods.WriteProcessMemory(_hProc, new IntPtr(addr), data, data.Length, out written);
        }

        private long ReadInt64(long addr) { return BitConverter.ToInt64(ReadBytes(addr, 8), 0); }
        private int ReadInt32(long addr) { return BitConverter.ToInt32(ReadBytes(addr, 4), 0); }
        private float ReadFloat(long addr) { return BitConverter.ToSingle(ReadBytes(addr, 4), 0); }
        private void WriteInt32(long addr, int v) { WriteBytes(addr, BitConverter.GetBytes(v)); }
        private void WriteFloat(long addr, float v) { WriteBytes(addr, BitConverter.GetBytes(v)); }

        [STAThread]
        static void Main()
        {
            bool createdNew;
            using (var mutex = new Mutex(true, "AncestorsLegacyTrainer_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show("Ancestors Legacy Trainer is already running!", "Already Running", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrainerForm());
            }
        }
    }
}
