using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace AirborneLogistics
{
    internal sealed class ZoneMapMarkers : IDisposable
    {
        private static readonly Color MarkerColor = new Color(0.4f, 1f, 0.8f, 1f);
        private readonly List<(RectTransform Root, Image Area, Text Label)> markers = new();
        private RectTransform? layer;
        private Text? statusLabel;
        private Texture2D? ringTexture;
        private Sprite? ringSprite;
        private Font? labelFont;

        internal void Render(IReadOnlyList<ResupplyZone>? fixedZones, ResupplyZone? testZone, ResupplyZone? movingZone,
            bool showExpanded, bool showMinimap, string? tankerStatus)
        {
            var map = SceneSingleton<DynamicMap>.i;
            bool expanded = DynamicMap.mapMaximized;
            if (map == null || !(expanded ? showExpanded : showMinimap) || map.iconLayer == null || map.mapImage == null ||
                map.mapDisplayFactor <= 0)
            {
                Hide();
                return;
            }

            RenderStatus(map, expanded ? tankerStatus : null);

            if (layer == null || layer.parent != map.iconLayer.transform)
            {
                if (layer != null)
                    UnityEngine.Object.Destroy(layer.gameObject);
                markers.Clear();
                layer = CreateRect("Airborne Logistics zones", map.iconLayer.transform);
            }

            float scale = Mathf.Abs(map.mapImage.transform.localScale.x);
            float labelScale = scale > 0.001f ? 1f / scale : 1f;
            int used = 0;
            if (testZone != null)
                Draw(testZone, map.mapDisplayFactor, labelScale, expanded, ref used);
            if (movingZone != null)
                Draw(movingZone, map.mapDisplayFactor, labelScale, expanded, ref used);
            if (fixedZones != null)
            {
                foreach (var zone in fixedZones)
                    Draw(zone, map.mapDisplayFactor, labelScale, expanded, ref used);
            }
            for (int index = used; index < markers.Count; index++)
                markers[index].Root.gameObject.SetActive(false);
            layer.gameObject.SetActive(used > 0);
        }

        private void Draw(ResupplyZone zone, float displayFactor, float labelScale, bool expanded, ref int used)
        {
            if (zone.Center is not GlobalPosition center)
                return;
            if (used == markers.Count)
                markers.Add(CreateMarker(layer!));

            var marker = markers[used++];
            marker.Root.localPosition = new Vector3(center.x, center.z, 0f) * displayFactor;
            marker.Area.rectTransform.sizeDelta = Vector2.one * (2f * zone.Radius * displayFactor);
            marker.Label.text = expanded ? "+  RESUPPLY" : "+";
            marker.Label.rectTransform.localScale = Vector3.one * labelScale;
            marker.Root.gameObject.SetActive(true);
        }

        private void RenderStatus(DynamicMap map, string? status)
        {
            var parent = map.GetComponent<RectTransform>() ?? map.iconLayer.transform.parent as RectTransform;
            if (status == null || parent == null)
            {
                if (statusLabel != null)
                    statusLabel.rectTransform.parent.gameObject.SetActive(false);
                return;
            }

            if (statusLabel == null || statusLabel.rectTransform.parent != parent)
            {
                if (statusLabel != null)
                    UnityEngine.Object.Destroy(statusLabel.rectTransform.parent.gameObject);
                var rect = CreateRect("Tanker status", parent);
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
                rect.pivot = new Vector2(0.5f, 1f);
                rect.anchoredPosition = new Vector2(0f, -32f);
                rect.sizeDelta = new Vector2(320f, 28f);
                var background = rect.gameObject.AddComponent<Image>();
                background.color = new Color(0.02f, 0.08f, 0.07f, 0.9f);
                background.raycastTarget = false;
                var label = CreateRect("Label", rect);
                label.anchorMin = Vector2.zero;
                label.anchorMax = Vector2.one;
                statusLabel = label.gameObject.AddComponent<Text>();
                statusLabel.font = labelFont ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                statusLabel.fontSize = 14;
                statusLabel.alignment = TextAnchor.MiddleCenter;
                statusLabel.color = MarkerColor;
                statusLabel.raycastTarget = false;
            }

            string text = $"Tanker · {status}";
            if (statusLabel.text != text)
                statusLabel.text = text;
            statusLabel.rectTransform.parent.gameObject.SetActive(true);
        }

        private (RectTransform Root, Image Area, Text Label) CreateMarker(RectTransform parent)
        {
            var root = CreateRect("Resupply zone", parent);
            var ring = CreateRect("Area", root).gameObject.AddComponent<Image>();
            ring.sprite = GetRingSprite();
            ring.color = MarkerColor;
            ring.raycastTarget = false;

            var label = CreateRect("Label", root).gameObject.AddComponent<Text>();
            labelFont ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.font = labelFont;
            label.fontSize = 14;
            label.fontStyle = FontStyle.Bold;
            label.color = MarkerColor;
            label.alignment = TextAnchor.MiddleCenter;
            label.raycastTarget = false;
            label.rectTransform.sizeDelta = new Vector2(120f, 22f);
            return (root, ring, label);
        }

        private static RectTransform CreateRect(string name, Transform parent)
        {
            var obj = new GameObject(name, typeof(RectTransform));
            obj.layer = parent.gameObject.layer;
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = Vector2.zero;
            return rect;
        }

        private Sprite GetRingSprite()
        {
            if (ringSprite != null)
                return ringSprite;

            const int size = 128;
            const float radius = (size - 1) * 0.5f;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = new Vector2(x - radius, y - radius).magnitude;
                    byte alpha = (byte)(180f * Mathf.Clamp01(1.5f - Mathf.Abs(distance - (radius - 1f))));
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }

            ringTexture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            ringTexture.wrapMode = TextureWrapMode.Clamp;
            ringTexture.SetPixels32(pixels);
            ringTexture.Apply(false, true);
            ringSprite = Sprite.Create(ringTexture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f),
                100f, 0, SpriteMeshType.FullRect);
            return ringSprite;
        }

        internal void Hide()
        {
            if (layer != null)
                layer.gameObject.SetActive(false);
            if (statusLabel != null)
                statusLabel.rectTransform.parent.gameObject.SetActive(false);
        }

        public void Dispose()
        {
            UnityEngine.Object.Destroy(layer == null ? null : layer.gameObject);
            if (statusLabel != null)
                UnityEngine.Object.Destroy(statusLabel.rectTransform.parent.gameObject);
            UnityEngine.Object.Destroy(ringSprite);
            UnityEngine.Object.Destroy(ringTexture);
            markers.Clear();
        }
    }
}
