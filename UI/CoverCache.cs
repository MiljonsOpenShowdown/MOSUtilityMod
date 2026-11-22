using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace MOSUtilityMod.UI
{
    /// <summary>
    /// Downloads cover art with UnityWebRequest (callbacks arrive on the main thread) and owns the textures,
    /// so they can be destroyed on Dispose. Main thread only.
    /// </summary>
    internal sealed class CoverCache : IDisposable
    {
        private const float AspectTolerance = 0.001f;

        private readonly Dictionary<string, Sprite> _sprites = new Dictionary<string, Sprite>();
        private readonly Dictionary<string, Sprite> _crops = new Dictionary<string, Sprite>(); // one per url: the last aspect asked for
        private readonly Dictionary<string, float> _cropAspects = new Dictionary<string, float>(); // that aspect (the crop's own is pixel-rounded)
        private readonly Dictionary<string, List<Action<Sprite>>> _pending = new Dictionary<string, List<Action<Sprite>>>();
        private readonly List<UnityWebRequest> _requests = new List<UnityWebRequest>();
        private bool _disposed;

        /// <summary>Invokes <paramref name="onLoaded"/> (possibly immediately) with the sprite, or never if loading fails.</summary>
        public void Get(string url, Action<Sprite> onLoaded)
        {
            if (_disposed || string.IsNullOrEmpty(url))
            {
                return;
            }

            if (_sprites.TryGetValue(url, out var cached))
            {
                if (cached != null)
                {
                    onLoaded(cached);
                }

                return;
            }

            if (_pending.TryGetValue(url, out var waiters))
            {
                waiters.Add(onLoaded);
                return;
            }

            UnityWebRequest request;
            try
            {
                request = UnityWebRequestTexture.GetTexture(url, true);
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Bad cover URL '{url}': {ex.Message}");
                _sprites[url] = null;
                return;
            }

            _pending[url] = new List<Action<Sprite>> { onLoaded };
            _requests.Add(request);
            request.SendWebRequest().completed += _ => OnCompleted(url, request);
        }

        private void OnCompleted(string url, UnityWebRequest request)
        {
            _requests.Remove(request);
            if (_disposed)
            {
                request.Dispose();
                return;
            }

            Sprite sprite = null;
            try
            {
                if (string.IsNullOrEmpty(request.error))
                {
                    var texture = DownloadHandlerTexture.GetContent(request);
                    if (texture != null)
                    {
                        texture.wrapMode = TextureWrapMode.Clamp;
                        sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
                    }
                }
                else
                {
                    Plugin.Log.Debug($"Cover download failed '{url}': {request.error}");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug($"Cover decode failed '{url}': {ex.Message}");
            }
            finally
            {
                request.Dispose();
            }

            _sprites[url] = sprite;
            if (_pending.TryGetValue(url, out var waiters))
            {
                _pending.Remove(url);
                if (sprite != null)
                {
                    foreach (var waiter in waiters)
                    {
                        waiter(sprite);
                    }
                }
            }
        }

        /// <summary>
        /// <paramref name="cover"/> (a sprite from <see cref="Get"/> for <paramref name="url"/>) centre-cropped to
        /// <paramref name="aspect"/> (width / height), sharing the cover's texture. One crop per url is kept: asking for
        /// another aspect (the flow grid's cell size changed) destroys the previous crop, so crops stay bounded by the
        /// number of covers. All chips showing a url use the same cell aspect and are re-shown together, so none keeps a
        /// destroyed crop on screen.
        /// </summary>
        public Sprite Crop(string url, Sprite cover, float aspect)
        {
            if (_crops.TryGetValue(url, out var crop) && crop != null)
            {
                if (Mathf.Abs(_cropAspects[url] - aspect) < AspectTolerance * aspect)
                {
                    return crop;
                }

                UnityEngine.Object.Destroy(crop);
            }

            var texture = cover.texture;
            float width = texture.width;
            float height = texture.height;
            var rect = width / height > aspect
                ? new Rect(Mathf.Round((width - height * aspect) / 2f), 0f, Mathf.Round(height * aspect), height)
                : new Rect(0f, Mathf.Round((height - width / aspect) / 2f), width, Mathf.Round(width / aspect));
            crop = Sprite.Create(texture, rect, new Vector2(0.5f, 0.5f), 100f);
            _crops[url] = crop;
            _cropAspects[url] = aspect;
            return crop;
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var request in _requests)
            {
                request.Abort();
            }

            _requests.Clear();
            _pending.Clear();
            foreach (var crop in _crops.Values)
            {
                if (crop != null)
                {
                    UnityEngine.Object.Destroy(crop); // shares its cover's texture, destroyed below
                }
            }

            _crops.Clear();
            _cropAspects.Clear();
            foreach (var sprite in _sprites.Values)
            {
                if (sprite != null)
                {
                    UnityEngine.Object.Destroy(sprite.texture);
                    UnityEngine.Object.Destroy(sprite);
                }
            }

            _sprites.Clear();
        }
    }
}
