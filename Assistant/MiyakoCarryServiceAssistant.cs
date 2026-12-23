global using ClientLocales = MiyakoCarryService.Client.Utils.Locales;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using KeyboardShortcut = BepInEx.Unity.IL2CPP.Configuration.KeyboardShortcut;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Assistant.Enums;
using MiyakoCarryService.Assistant.Mgrs;
using MiyakoCarryService.Assistant.Models;
using MiyakoCarryService.Assistant.Services;
using MiyakoCarryService.Assistant.Utils;
using MiyakoCarryService.Client;
using MiyakoCarryService.Client.Api;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Extensions;
using UnityEngine;

namespace MiyakoCarryService.Assistant
{
    [BepInPlugin(AssistantGUID, AssistantPluginName, MiyakoCarryServicePlugin.BepInExClientVersion)]
    [BepInProcess(MiyakoCarryServicePlugin.EFTapp)]
    [BepInDependency(MiyakoCarryServicePlugin.McsGUID, BepInDependency.DependencyFlags.HardDependency)]
    [BepInDependency(MiyakoCarryServicePlugin.FikaGUID, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class MiyakoCarryServiceAssistantPlugin : BasePlugin
    {
        public const string AssistantGUID = "top.himesamanoyume.miyakocarryservice.assistant";
#if DEBUG
        public const string AssistantPluginName = "姫様の夢 MiyakoCarryServiceAssistant DebugBuild";
#else
        public const string AssistantPluginName = "姫様の夢 MiyakoCarryServiceAssistant";
#endif

        public static MiyakoCarryServiceAssistantPlugin Instance;

        #region Assistant

        public static ConfigEntry<bool> VoiceEnabled;
        public static ConfigEntry<EVoiceTriggerMode> VoiceTriggerMode;
        public static ConfigEntry<KeyboardShortcut> VoiceHotKey;
        public static ConfigEntry<float> VoiceCaptureMaxSeconds;
        public static ConfigEntry<float> VoiceVadEnergyThreshold;
        public static ConfigEntry<float> VoiceVadSilenceSeconds;
        public static ConfigEntry<bool> VoiceFeedbackNotification;
        public static ConfigEntry<string> RecordDevice;
        public static ConfigEntry<string> HttpProxyHost;
        public static ConfigEntry<string> HttpProxyPort;
        public static ConfigEntry<ESttProvider> SttProvider;
        public static ConfigEntry<string> SttApiKey;
        public static ConfigEntry<string> SttApiSecret;
        public static ConfigEntry<string> SttBaseUrl;
        public static ConfigEntry<string> SttModelId;
        public static ConfigEntry<string> SttLanguage;
        public static ConfigEntry<int> SttTimeoutSec;
        public static ConfigEntry<ELlmProvider> LlmProvider;
        public static ConfigEntry<string> LlmApiKey;
        public static ConfigEntry<string> LlmApiSecret;
        public static ConfigEntry<string> LlmBaseUrl;
        public static ConfigEntry<string> LlmModelId;
        public static ConfigEntry<string> LlmSystemPrompt;
        public static ConfigEntry<double> LlmTemperature;
        public static ConfigEntry<int> LlmMaxTokens;
        public static ConfigEntry<int> LlmTimeoutSec;
        public static ConfigEntry<string> LlmReasoningEffort;

        public static ConfigEntry<bool> SttDebugEnabled;
        public static ConfigEntry<string> SttDebugText;
        public static ConfigEntry<bool> LlmDebugSend;
        public static ConfigEntry<string> LlmDebugResult;
        public static ConfigEntry<bool> LlmDebugAutoEnabled;
        public static ConfigEntry<string> LlmDebugAutoResult;
        public static ConfigEntry<bool> VoiceDebugPlay;
        public static ConfigEntry<string> VoiceDebugVadText;

        #endregion

        public static float[] LastVoiceSamples;
        public static int LastVoiceSampleRate;
        public static int LastVoiceChannels;


        public override void Load()
        {
            Instance = this;
            SetupConfig();
            AssistantHttpClient.Init();

            McsEventApi.Notify(new GameLoopMgrEnableEvent
            {
                MgrTypes = [typeof(VoiceMgr)]
            });
        }

        public override bool Unload()
        {
            return true;
        }

        private void SetupConfig()
        {
            #region ASSISTANT

            const string section = Locales.ASSISTANT_SECTION;
            const int order = 400;

            VoiceEnabled = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICEENABLED_KEY,
                false,
                Locales.VOICEENABLED_DESCRIPTION
            );

            VoiceTriggerMode = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICETRIGGERMODE_KEY,
                EVoiceTriggerMode.PushToTalk,
                Locales.VOICETRIGGERMODE_DESCRIPTION,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = static entry => McsConfigApi.CustomDrawer(entry,
                        new Dictionary<EVoiceTriggerMode, string>
                        {
                            { EVoiceTriggerMode.PushToTalk, Locales.VOICETRIGGERMODEPUSH2TALK.McsLocalized() },
                            { EVoiceTriggerMode.FreeTalk, Locales.VOICETRIGGERMODEFREETALK.McsLocalized() },
                        }, 2
                    )
                }
            );

            VoiceHotKey = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICEHOTKEY_KEY,
                new KeyboardShortcut(),
                Locales.VOICEHOTKEY_DESCRIPTION
            );

            VoiceCaptureMaxSeconds = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICECAPTUREMAXSECONDS_KEY,
                15f,
                Locales.VOICECAPTUREMAXSECONDS_DESCRIPTION,
                new AcceptableValueRange<float>(3f, 60f)
            );

            VoiceVadEnergyThreshold = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICEVADENERGYTHRESHOLD_KEY,
                0.01f,
                Locales.VOICEVADENERGYTHRESHOLD_DESCRIPTION,
                new AcceptableValueRange<float>(0.001f, 0.3f)
            );

            VoiceVadSilenceSeconds = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICEVADSILENCESECONDS_KEY,
                1f,
                Locales.VOICEVADSILENCESECONDS_DESCRIPTION,
                new AcceptableValueRange<float>(0.5f, 5f)
            );

            VoiceFeedbackNotification = McsConfigApi.RegisterConfig(
                section, order,
                Locales.VOICEFEEDBACKNOTIFICATION_KEY,
                true,
                Locales.VOICEFEEDBACKNOTIFICATION_DESCRIPTION
            );

            List<string> recordDevices = ["Default"];
            var devices = Microphone.devices;
            if (devices != null)
            {
                for (int i = 0; i < devices.Length; i++)
                {
                    var device = devices[i];
                    if (!string.IsNullOrEmpty(device) && !recordDevices.Contains(device))
                    {
                        recordDevices.Add(device);
                    }
                }
            }

            RecordDevice = McsConfigApi.RegisterConfig(
                section, order,
                Locales.RECORDDEVICE_KEY,
                "Default",
                Locales.RECORDDEVICE_DESCRIPTION,
                new AcceptableValueList<string>(recordDevices.ToArray())
            );

            SttProvider = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTPROVIDER_KEY,
                ESttProvider.OpenAICompatible,
                Locales.STTPROVIDER_DESCRIPTION,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = static entry => McsConfigApi.CustomDrawer(entry,
                        new Dictionary<ESttProvider, string>
                        {
                            { ESttProvider.OpenAICompatible, Locales.SttProviderOpenAICompatible.McsLocalized() },
                            { ESttProvider.AzureSpeech, Locales.STTPROVIDERAZURESPEECH.McsLocalized() },
                            { ESttProvider.GoogleSpeech, Locales.STTPROVIDERGOOGLESPEECH.McsLocalized() },
                            { ESttProvider.AliyunNls, Locales.STTPROVIDERALIYUNNLS.McsLocalized() },
                            { ESttProvider.TencentAsr, Locales.STTPROVIDERTENCENTASR.McsLocalized() },
                            { ESttProvider.XfyunIat, Locales.STTPROVIDERXFYUNIAT.McsLocalized() },
                            { ESttProvider.VolcIat, Locales.STTPROVIDERVOLCIAT.McsLocalized() },
                            { ESttProvider.BaiduAsr, Locales.STTPROVIDERBAIDUASR.McsLocalized() },
                        }, 2
                    )
                }
            );

            SttApiKey = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTAPIKEY_KEY,
                "",
                Locales.STTAPIKEY_DESCRIPTION
            );

            SttApiSecret = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTAPISECRET_KEY,
                "",
                Locales.STTAPISECRET_DESCRIPTION
            );

            SttBaseUrl = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTBASEURL_KEY,
                "",
                Locales.STTBASEURL_DESCRIPTION
            );

            SttModelId = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTMODELID_KEY,
                "",
                Locales.STTMODELID_DESCRIPTION
            );

            SttLanguage = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTLANGUAGE_KEY,
                "",
                Locales.STTLANGUAGE_DESCRIPTION
            );

            SttTimeoutSec = McsConfigApi.RegisterConfig(
                section, order,
                Locales.STTTIMEOUTSEC_KEY,
                15,
                Locales.STTTIMEOUTSEC_DESCRIPTION,
                new AcceptableValueRange<int>(3, 120)
            );

            LlmProvider = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMPROVIDER_KEY,
                ELlmProvider.OpenAICompatible,
                Locales.LLMPROVIDER_DESCRIPTION,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = static entry => McsConfigApi.CustomDrawer(entry,
                        new Dictionary<ELlmProvider, string>
                        {
                            { ELlmProvider.OpenAICompatible, Locales.LLMPROVIDEROPENAICOMPATIBLE.McsLocalized() },
                            { ELlmProvider.Anthropic, Locales.LLMPROVIDERANTHROPIC.McsLocalized() },
                            { ELlmProvider.GoogleGemini, Locales.LLMPROVIDERGOOGLEGEMINI.McsLocalized() },
                            { ELlmProvider.DashScope, Locales.LLMPROVIDERDASHSCOPE.McsLocalized() },
                            { ELlmProvider.Zhipu, Locales.LLMPROVIDERZHIPU.McsLocalized() },
                            { ELlmProvider.Qianfan, Locales.LLMPROVIDERQIANFAN.McsLocalized() },
                            { ELlmProvider.Spark, Locales.LLMPROVIDERSPARK.McsLocalized() },
                            { ELlmProvider.MiniMax, Locales.LLMPROVIDERMINIMAX.McsLocalized() },
                        }, 2
                    )
                }
            );

            LlmApiKey = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMAPIKEY_KEY,
                "",
                Locales.LLMAPIKEY_DESCRIPTION
            );

            LlmApiSecret = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMAPISECRET_KEY,
                "",
                Locales.LLMAPISECRET_DESCRIPTION
            );

            LlmBaseUrl = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMBASEURL_KEY,
                "",
                Locales.LLMBASEURL_DESCRIPTION
            );

            LlmModelId = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMMODELID_KEY,
                "",
                Locales.LLMMODELID_DESCRIPTION
            );

            LlmSystemPrompt = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMSYSTEMPROMPT_KEY,
                "",
                Locales.LLMSYSTEMPROMPT_DESCRIPTION
            );

            LlmTemperature = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMTEMPERATURE_KEY,
                0.2,
                Locales.LLMTEMPERATURE_DESCRIPTION,
                new AcceptableValueRange<double>(0d, 2d)
            );

            LlmMaxTokens = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMMAXTOKENS_KEY,
                10107,
                Locales.LLMMAXTOKENS_DESCRIPTION,
                new AcceptableValueRange<int>(64, 40960)
            );

            LlmTimeoutSec = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMTIMEOUTSEC_KEY,
                15,
                Locales.LLMTIMEOUTSEC_DESCRIPTION,
                new AcceptableValueRange<int>(3, 120)
            );

            LlmReasoningEffort = McsConfigApi.RegisterConfig(
                section, order,
                Locales.LLMREASONINGEFFORT_KEY,
                "none",
                Locales.LLMREASONINGEFFORT_DESCRIPTION,
                new AcceptableValueList<string>(["none", "default", "low", "medium", "high", "max"])
            );

            HttpProxyHost = McsConfigApi.RegisterConfig(
                section, order,
                Locales.HTTPPROXYHOST_KEY,
                "",
                Locales.HTTPPROXYHOST_DESCRIPTION
            );

            HttpProxyPort = McsConfigApi.RegisterConfig(
                section, order,
                Locales.HTTPPROXYPORT_KEY,
                "",
                Locales.HTTPPROXYPORT_DESCRIPTION
            );

            #endregion
            #region DEBUG

            const int debugOrder = 2000;

            SttDebugEnabled = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.STTDEBUGENABLED_KEY,
                false,
                Locales.STTDEBUGENABLED_DESCRIPTION,
                needNotify: false
            );

            SttDebugText = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.STTDEBUGTEXT_KEY,
                "",
                Locales.STTDEBUGTEXT_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = DrawDebugReadonlyText,
                    HideDefaultButton = true,
                }
            );

            VoiceDebugVadText = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.VOICEDEBUGVADTEXT_KEY,
                "",
                Locales.VOICEDEBUGVADTEXT_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = DrawDebugReadonlyText,
                    HideDefaultButton = true,
                }
            );

            LlmDebugSend = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.LLMDEBUGSEND_KEY,
                false,
                Locales.LLMDEBUGSEND_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = static entry =>
                    {
                        if (GUILayout.Button(Locales.LLMDEBUGSEND_KEY.McsLocalized(), GUILayout.ExpandWidth(true)))
                        {
                            _ = RunLlmDebugTestAsync();
                        }
                    },
                    HideDefaultButton = true,
                }
            );

            LlmDebugResult = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.LLMDEBUGRESULT_KEY,
                "",
                Locales.LLMDEBUGRESULT_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = DrawDebugReadonlyText,
                    HideDefaultButton = true,
                }
            );

            LlmDebugAutoEnabled = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.LLMDEBUGAUTOENABLED_KEY,
                false,
                Locales.LLMDEBUGAUTOENABLED_DESCRIPTION,
                needNotify: false
            );

            LlmDebugAutoResult = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.LLMDEBUGAUTORESULT_KEY,
                "",
                Locales.LLMDEBUGAUTORESULT_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = DrawDebugReadonlyText,
                    HideDefaultButton = true,
                }
            );

            VoiceDebugPlay = McsConfigApi.RegisterConfig(
                ClientLocales.DEBUG, debugOrder,
                Locales.VOICEDEBUGPLAY_KEY,
                false,
                Locales.VOICEDEBUGPLAY_DESCRIPTION,
                needNotify: false,
                customAttributes: new ConfigurationManagerAttributes
                {
                    CustomDrawer = static entry =>
                    {
                        if (GUILayout.Button(Locales.VOICEDEBUGPLAY_KEY.McsLocalized(), GUILayout.ExpandWidth(true)))
                        {
                            try
                            {
                                var samples = LastVoiceSamples;
                                if (samples == null || samples.Length == 0 || Instance == null)
                                {
                                    return;
                                }
                                var channels = Math.Max(1, Math.Min(2, LastVoiceChannels));
                                var sampleRate = LastVoiceSampleRate > 0 ? LastVoiceSampleRate : 44100;
                                var clip = AudioClip.Create("mcs-voice-playback", samples.Length, channels, sampleRate, false);
                                clip.SetData(samples.ToIl2CppStructArray(), 0);
                                var source = GetDebugAudioSource();
                                source.spatialBlend = 0f;
                                source.PlayOneShot(clip);
                                UnityEngine.Object.Destroy(clip, clip.length + 1f);
                            }
                            catch
                            {
                                
                            }
                        }
                    },
                    HideDefaultButton = true,
                }
            );

            #endregion
        }

        private static AudioSource _debugAudioSource;

        private static AudioSource GetDebugAudioSource()
        {
            if (_debugAudioSource != null)
            {
                return _debugAudioSource;
            }

            var gameObject = new GameObject("McsVoiceDebugAudioSource")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            UnityEngine.Object.DontDestroyOnLoad(gameObject);
            _debugAudioSource = gameObject.AddComponent(ManagedArguments.ToIl2CppType(typeof(AudioSource))).TryCast<AudioSource>();
            return _debugAudioSource;
        }

        private static GUIStyle _debugReadonlyStyle;

        private static void DrawDebugReadonlyText(ConfigEntryBase entry)
        {
            _debugReadonlyStyle ??= new GUIStyle(GUI.skin.label)
            {
                wordWrap = true,
                stretchWidth = true,
            };
            GUILayout.Label((string)entry.BoxedValue ?? "", _debugReadonlyStyle);
        }

        private static async Task RunLlmDebugTestAsync()
        {
            LlmDebugResult.Value = Locales.LLM_DEBUG_REQUESTING.McsLocalized();
            try
            {
                var settings = new ProviderSettings
                {
                    ApiKey = LlmApiKey.Value,
                    ApiSecret = LlmApiSecret.Value,
                    BaseUrl = LlmBaseUrl.Value,
                    ModelId = LlmModelId.Value,
                    SystemPrompt = LlmSystemPrompt.Value,
                    Temperature = LlmTemperature.Value,
                    MaxTokens = LlmMaxTokens.Value,
                    TimeoutSec = LlmTimeoutSec.Value,
                    ReasoningEffort = LlmReasoningEffort.Value,
                };

                var dispatcher = new LlmDispatcher(LlmProvider.Value);
                var reply = await dispatcher.PingAsync(settings, CancellationToken.None).ConfigureAwait(true);

                LlmDebugResult.Value = reply.IndexOf("pong", StringComparison.OrdinalIgnoreCase) >= 0 ? "pong" : reply;
            }
            catch (Exception ex)
            {
                LlmDebugResult.Value = string.Format(Locales.LLM_DEBUG_ERROR.McsLocalized(), ex.Message);
            }
        }
    }
}