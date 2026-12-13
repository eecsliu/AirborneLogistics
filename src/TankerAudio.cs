using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.Networking;

namespace AirborneLogistics
{
    internal sealed class TankerAudio : IDisposable
    {
        private readonly ManualLogSource log;
        private readonly ConfigEntry<float> volume;
        private readonly Queue<string> pending = new();
        private readonly string directory = Path.Combine(
            Path.GetDirectoryName(typeof(TankerAudio).Assembly.Location)!, "audio");
        private AudioSource? source;
        private UnityWebRequest? request;

        internal TankerAudio(ConfigFile config, ManualLogSource log, string section)
        {
            this.log = log;
            volume = config.Bind(section, "TankerCalloutVolume", 0.5f, new ConfigDescription(
                "Volume of tanker voice lines. Set to 0 to mute or 1 for full volume.",
                new AcceptableValueRange<float>(0f, 1f)));
        }

        internal void Enqueue(string clip) => pending.Enqueue(clip);

        internal void Update()
        {
            if (source != null && source.isPlaying)
                return;

            ReleaseClip();
            if (request != null)
            {
                if (!request.isDone)
                    return;

                using var loaded = request;
                request = null;
                if (loaded.result != UnityWebRequest.Result.Success)
                {
                    log.LogWarning($"Could not load tanker audio from {loaded.url}: {loaded.error}");
                    return;
                }

                if (source == null)
                {
                    source = new GameObject("Airborne Logistics tanker audio").AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.spatialBlend = 0f;
                }

                source.clip = DownloadHandlerAudioClip.GetContent(loaded);
                source.volume = volume.Value;
                source.Play();
                return;
            }

            if (pending.Count == 0)
                return;

            string path = Path.Combine(directory, pending.Dequeue() + ".mp3");
            if (!File.Exists(path))
            {
                log.LogWarning($"Tanker audio file missing: {path}");
                return;
            }

            request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.MPEG);
            request.SendWebRequest();
        }

        private void ReleaseClip()
        {
            if (source == null || source.clip == null)
                return;

            UnityEngine.Object.Destroy(source.clip);
            source.clip = null;
        }

        internal void Stop()
        {
            pending.Clear();
            request?.Abort();
            request?.Dispose();
            request = null;
            if (source != null)
                source.Stop();
            ReleaseClip();
        }

        public void Dispose()
        {
            Stop();
            if (source != null)
                UnityEngine.Object.Destroy(source.gameObject);
        }
    }
}
