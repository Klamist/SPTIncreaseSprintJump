using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace SuperSprintJump
{
    [BepInPlugin("ciallo.SuperSprintJump", "Super Sprint Jump", "2.1.0")]
    public class SpeedControlPlugin : BasePlugin
    {
        internal static ConfigEntry<float> SprintSpeedMultiplier;
        internal static ConfigEntry<bool> SpeedBreakLimit;
        internal static ConfigEntry<float> JumpMultiplier;
        internal static ConfigEntry<bool> NoFallDamage;
        internal static ConfigEntry<bool> WalkAcceleration;

        private static ConfigEntry<float> sprintStep;
        private static ConfigEntry<KeyboardShortcut> increaseSpeedKey;
        private static ConfigEntry<KeyboardShortcut> decreaseSpeedKey;
        private static ConfigEntry<float> jumpStep;
        private static ConfigEntry<KeyboardShortcut> increaseJumpKey;
        private static ConfigEntry<KeyboardShortcut> decreaseJumpKey;
        internal static ConfigEntry<bool> GuiEnabled;
        internal static ConfigEntry<int> GuiPosX;
        internal static ConfigEntry<int> GuiPosY;

        internal static ManualLogSource Logger;
        internal static SpeedControlPlugin Instance;

        public override void Load()
        {
            Logger = Log;
            Instance = this;

            SprintSpeedMultiplier = Config.Bind("General", "Sprint Speed Multiplier", 1.0f,
                new ConfigDescription("Physical effect will limit actual speed to not higher than 1.5~2.0x",
                new AcceptableValueRange<float>(1.0f, 20.0f)));

            SpeedBreakLimit = Config.Bind("General", "Sprint Speed Overlimit (?)", false,
                new ConfigDescription("Break physical speed limit.\n" +
                "Buggy: Speed > 3x will get uphill obstacled and downhill floated, and >10x might run into ground and die."));

            JumpMultiplier = Config.Bind("General", "Jump Height Multiplier", 1.0f,
                new ConfigDescription("Sprint+Jump distance depends on Sprint Speed coef.\n" +
                "Recommend coef: sprint > jump/2. Sprint overlimit won't affect jump, can be disabled if use high sprint coef.",
                new AcceptableValueRange<float>(1.0f, 20.0f)));

            NoFallDamage = Config.Bind("General", "No Fall Damage (?)", false,
                new ConfigDescription("Fall damage is auto divided by Jump Height coef. This is for remove fall damage."));

            WalkAcceleration = Config.Bind("General", "Walk Acceleration (?)", false,
                new ConfigDescription("Speed multiplier also works on normal W A S D walking, but makes the hands look clumsy."));

            sprintStep = Config.Bind("Hotkeys", "Sprint Changing Step", 0.25f);
            decreaseSpeedKey = Config.Bind("Hotkeys", "Sprint Speed -", new KeyboardShortcut(KeyCode.KeypadMinus));
            increaseSpeedKey = Config.Bind("Hotkeys", "Sprint Speed +", new KeyboardShortcut(KeyCode.KeypadPlus));
            jumpStep = Config.Bind("Hotkeys", "Jump Changing Step", 0.5f);
            decreaseJumpKey = Config.Bind("Hotkeys", "Jump Height -", new KeyboardShortcut(KeyCode.None));
            increaseJumpKey = Config.Bind("Hotkeys", "Jump Height +", new KeyboardShortcut(KeyCode.None));

            GuiEnabled = Config.Bind("HUD", "Ingame HUD", true);
            GuiPosX = Config.Bind("HUD", "Text Position X", 100);
            GuiPosY = Config.Bind("HUD", "Text Position Y", Screen.height - 150);

            Il2CppInjection.RegisterAll(typeof(SpeedControlPlugin).Assembly, Log);
            AddComponent<SpeedControlPluginRunner>();

            new Patch_JumpEnter().Enable();
            new Patch_HandleFall().Enable();
            new Patch_ApplyMotion().Enable();
            new Patch_OnGameStarted().Enable();
        }

        internal void PluginUpdate()
        {
            if (increaseSpeedKey.Value.MainKey != KeyCode.None && UnityInput.Current.GetKeyDown(increaseSpeedKey.Value.MainKey))
                SprintSpeedMultiplier.Value = Mathf.Min(20f, SprintSpeedMultiplier.Value + sprintStep.Value);
            if (decreaseSpeedKey.Value.MainKey != KeyCode.None && UnityInput.Current.GetKeyDown(decreaseSpeedKey.Value.MainKey))
                SprintSpeedMultiplier.Value = Mathf.Max(1.0f, SprintSpeedMultiplier.Value - sprintStep.Value);
            if (increaseJumpKey.Value.MainKey != KeyCode.None && UnityInput.Current.GetKeyDown(increaseJumpKey.Value.MainKey))
                JumpMultiplier.Value = Mathf.Min(20f, JumpMultiplier.Value + jumpStep.Value);
            if (decreaseJumpKey.Value.MainKey != KeyCode.None && UnityInput.Current.GetKeyDown(decreaseJumpKey.Value.MainKey))
                JumpMultiplier.Value = Mathf.Max(1.0f, JumpMultiplier.Value - jumpStep.Value);
        }
    }

    public sealed class SpeedControlPluginRunner : MonoBehaviour
    {
        public SpeedControlPluginRunner(IntPtr pointer) : base(pointer) { }

        private void Update()
        {
            SpeedControlPlugin.Instance?.PluginUpdate();
        }
    }

    internal sealed class Patch_JumpEnter : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(JumpPlayerState), nameof(JumpPlayerState.Enter));

        [PatchPostfix]
        private static void Postfix(JumpPlayerState __instance)
        {
            GameWorld gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.MainPlayer == null)
                return;

            Player player = __instance.MovementContext._player;
            if (player == gameWorld.MainPlayer)
                __instance._liftForce *= Mathf.Sqrt(SpeedControlPlugin.JumpMultiplier.Value);
        }
    }

    internal sealed class Patch_HandleFall : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.HandleFall));

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController __instance, float height, ref float __result)
        {
            GameWorld gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.MainPlayer == null || __instance.Player != gameWorld.MainPlayer)
                return true;

            if (SpeedControlPlugin.NoFallDamage.Value)
            {
                __result = 0f;
                return false;
            }

            if (SpeedControlPlugin.JumpMultiplier.Value <= 1.0f)
                return true;

            float excessHeight = height - __instance._fallSafeHeight;
            if (excessHeight <= 0f)
            {
                __result = 0f;
                return false;
            }

            float damage = excessHeight * Mathf.Sqrt(excessHeight) *
                           BaseHealthController<ActiveHealthController.Effect>._settings.Falling.DamagePerMeter *
                           __instance.Player.Physical.FallDamageMultiplier;
            damage /= SpeedControlPlugin.JumpMultiplier.Value;

            __instance.ApplyDamage(EBodyPart.LeftLeg, damage, DamageHelper.FallDamage);
            __instance.ApplyDamage(EBodyPart.RightLeg, damage, DamageHelper.FallDamage);
            __result = damage;
            return false;
        }
    }

    internal sealed class Patch_ApplyMotion : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MovementState), nameof(MovementState.ApplyMotion));

        [PatchPrefix]
        private static void Prefix(ref Vector3 motion, float deltaTime, MovementState __instance)
        {
            GameWorld gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.MainPlayer == null)
                return;

            MovementContext context = __instance.MovementContext;
            if (context._player == gameWorld.MainPlayer &&
                (context.IsSprintEnabled || SpeedControlPlugin.WalkAcceleration.Value))
                motion *= SpeedControlPlugin.SprintSpeedMultiplier.Value;
        }

        [PatchPostfix]
        private static void Postfix(MovementState __instance, Vector3 motion, float deltaTime)
        {
            if (!SpeedControlPlugin.SpeedBreakLimit.Value)
                return;

            GameWorld gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.MainPlayer == null)
                return;

            MovementContext context = __instance.MovementContext;
            if (context._player == gameWorld.MainPlayer &&
                (context.IsSprintEnabled || SpeedControlPlugin.WalkAcceleration.Value))
            {
                float multiplier = SpeedControlPlugin.SprintSpeedMultiplier.Value;
                Vector3 extraMotion = motion * (multiplier - 1f);
                context._player.Transform.position += extraMotion * deltaTime;
            }
        }
    }

    internal sealed class Patch_OnGameStarted : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnGameStarted));

        [PatchPostfix]
        private static void Postfix(GameWorld __instance)
        {
            if (__instance.GetComponent<SpeedJumpHUD>() == null)
                __instance.gameObject.AddComponent<SpeedJumpHUD>();
        }
    }

    public sealed class SpeedJumpHUD : MonoBehaviour
    {
        private Texture2D backgroundTex;

        public SpeedJumpHUD(IntPtr pointer) : base(pointer) { }

        private void Awake()
        {
            backgroundTex = new Texture2D(1, 1);
            backgroundTex.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.3f));
            backgroundTex.Apply();
        }

        private void OnGUI()
        {
            if (!SpeedControlPlugin.GuiEnabled.Value || Singleton<GameWorld>.Instance?.MainPlayer == null)
                return;

            GUIStyle style = new GUIStyle(GUI.skin.label);
            style.fontSize = 16;
            style.normal.textColor = Color.white;

            string text = $"Sprint = {SpeedControlPlugin.SprintSpeedMultiplier.Value:F2}x\n" +
                          $"Jump = {SpeedControlPlugin.JumpMultiplier.Value:F2}x";
            Rect rect = new Rect(SpeedControlPlugin.GuiPosX.Value, SpeedControlPlugin.GuiPosY.Value, 114, 42);

            GUI.DrawTexture(rect, backgroundTex);
            GUI.Label(rect, text, style);
        }

        private void OnDestroy()
        {
            if (backgroundTex != null)
                Destroy(backgroundTex);
        }
    }
}
