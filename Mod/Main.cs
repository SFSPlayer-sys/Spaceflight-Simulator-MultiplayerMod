using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using SFS.IO;
using SFS.UI;
using SFS.Audio;
using SFS.Translations;
using ModLoader.Helpers;
using MultiplayerSFS.Common;
using Object = UnityEngine.Object;

namespace MultiplayerSFS.Mod
{
    public class Main : ModLoader.Mod// ! , IUpdatable
    {
        public static Main main;
        public static FolderPath buildPersistentFolder;
        public override string ModNameID => "multiplayersfs";
        public override string DisplayName => "SFS Multiplayer";
        public override string Author => "Astro The Rabbit, VerdiX, SFSGamer";
        public override string MinimumGameVersionNecessary => "1.5.10.2";
        public override string ModVersion => Ver.ModVersion;
        public override string Description => "Adds multiplayer to SFS!";

        public override Dictionary<string, string> Dependencies { get; } = new Dictionary<string, string> { { "UITools", "1.1.5" } };

        public override void Early_Load()
        {
            new Harmony(ModNameID).PatchAll();
            main = this;
        }

        public override void Load()
        {
            SceneHelper.OnWorldSceneLoaded += (Action) delegate
            {
                ServerUI.OnSceneChanged("world");
                if (!ClientManager.multiplayerEnabled)
                {
                    HostPanel.CreateUI();
                }
                if (ClientManager.multiplayerEnabled)
                {
                    ClientManager.ApplyCachedCheatStatus();
                    ChatWindow.CreateUI("world");
                }
            };
            SceneHelper.OnWorldSceneUnloaded += (Action) delegate
            {
                LocalManager.DestroyAllLocalRockets();
                ServerUI.DestroyHolders();
                HostPanel.DestroyUI();
                if (ClientManager.multiplayerEnabled)
                {
                    // * Send `UpdateControl` packet when the player leaves the world scene in multiplayer.
                    LocalManager.Player.controlledRocket.Value = -1;
                    ClientManager.SendPacket
                    (
                        new Packet_UpdatePlayerControl()
                        {
                            PlayerId = ClientManager.playerId,
                            RocketId = -1,
                        }
                    );
                    ChatWindow.DestroyUI();
                }
            };
            SceneHelper.OnBuildSceneLoaded += (Action) delegate
            {
                LocalManager.DestroyAllLocalRockets();
                ServerUI.OnSceneChanged("build");
                ChatWindow.CreateUI("build");
            };
            SceneHelper.OnBuildSceneUnloaded += (Action) delegate
            {
                ChatWindow.DestroyUI();
            };
            SceneHelper.OnHubSceneLoaded += (Action) delegate
            {
                LocalManager.DestroyAllLocalRockets();
                ServerUI.OnSceneChanged("hub");
                ChatWindow.CreateUI("hub");
            };
            SceneHelper.OnHubSceneUnloaded += (Action) delegate
            {
                ChatWindow.DestroyUI();
            };

            SceneHelper.OnHomeSceneLoaded += AddMultiplayerButton;
            AddMultiplayerButton();

            buildPersistentFolder = new FolderPath(ModFolder).Extend(".BlueprintPersistent");
            ModConfig.Load();
            
            Application.quitting += () => ClientManager.client?.Shutdown("Application quitting");
            
            ClientManager.multiplayerEnabled.OnChange += value =>
            {
                Application.runInBackground = value;
                if (!value)
                {
                    ChatWindow.DestroyCooldownTimer();
                }
            };
        }

        public static void AddMultiplayerButton()
        {
            ClientManager.multiplayerEnabled.Value = false;
            
            Transform buttons = GameObject.Find("Buttons").transform;
            GameObject playButton = GameObject.Find("Play Button");
            GameObject multiplayerButton = Object.Instantiate(playButton, buttons, true);
            multiplayerButton.GetComponent<RectTransform>().SetSiblingIndex(playButton.GetComponent<RectTransform>().GetSiblingIndex() + 1);

            var textAdapter = multiplayerButton.GetComponentInChildren<TextAdapter>();
            Object.Destroy(multiplayerButton.GetComponent<TranslationSelector>());
            multiplayerButton.name = "Multiplayer SFS - Button";
            textAdapter.Text = "Multiplayer";

            ButtonPC buttonPC = multiplayerButton.GetComponent<ButtonPC>();
            buttonPC.holdEvent = new HoldUnityEvent();
            buttonPC.clickEvent = new ClickUnityEvent();
            buttonPC.clickEvent.AddListener
            (
                delegate
                {
                    SoundPlayer.main.clickSound.Play();
                    JoinMenu.OpenMenu();
                }
            );
        }
    }
}
