using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Anaquel
{
    /// <summary>
    /// Three-way merge of the shared settings, so a computer only publishes what <i>it</i> changed. The shared file used to be rewritten whole by whichever
    /// computer saved last, which put the (older) values a second computer had loaded back over a newer setting made on the first: a folder entered in the
    /// morning was empty again in the afternoon. Now each value is taken from this computer when it changed it since it last read or wrote the file
    /// (<c>baseline</c>), and otherwise from what is on disk now, which keeps the other computers' changes.
    /// Keys this version does not know (written by the Mac port or a newer version) are always kept from the disk.
    /// </summary>
    internal static class SharedMerge
    {
        /// <summary>Properties that identify an element of a list of objects (feeds by address, rules by name) when it was edited here.</summary>
        static readonly string[] IdentityKeys = { "Id", "Url", "Name" };

        /// <param name="baseline">The settings as this computer last accounted for them (when it read or wrote the file).</param>
        /// <param name="local">The settings of this computer now.</param>
        /// <param name="disk">The shared file as it is now.</param>
        public static JsonNode Merge(JsonNode baseline, JsonNode local, JsonNode disk)
        {
            // Not touched here: whatever is on disk now (a change another computer made, or the same value)
            if (Same(local, baseline)) return (disk ?? local)?.DeepClone();

            // An object is merged property by property, so one changed setting does not drag the others along
            if (local is JsonObject localObject && disk is JsonObject diskObject)
            {
                var baselineObject = baseline as JsonObject ?? new JsonObject();
                var result = new JsonObject();
                foreach (var key in localObject.Select(p => p.Key).Union(diskObject.Select(p => p.Key)).ToList())
                {
                    var merged = Merge(
                        baselineObject.ContainsKey(key) ? baselineObject[key] : null,
                        localObject.ContainsKey(key) ? localObject[key] : null,
                        diskObject.ContainsKey(key) ? diskObject[key] : null);
                    if (merged != null) result[key] = merged;
                }
                return result;
            }

            // Changed here and not an object (a value, or a list as a whole): this computer's, keeping the unknown fields of the list elements
            return Overlay(disk, local);
        }

        /// <summary>
        /// This computer's settings laid over the file on disk: every value this version knows comes from <paramref name="local"/>, and the keys only the
        /// disk has (another platform's or a newer version's) stay. Used when there is no baseline to merge against, and for what changed here.
        /// </summary>
        public static JsonNode Overlay(JsonNode disk, JsonNode local)
        {
            if (local is JsonObject localObject && disk is JsonObject diskObject)
            {
                var result = new JsonObject();
                foreach (var pair in localObject)
                    result[pair.Key] = Overlay(diskObject.ContainsKey(pair.Key) ? diskObject[pair.Key] : null, pair.Value);
                foreach (var pair in diskObject)
                    if (!localObject.ContainsKey(pair.Key)) result[pair.Key] = pair.Value?.DeepClone();
                return result;
            }
            if (local is JsonArray localArray && disk is JsonArray diskArray) return OverlayList(diskArray, localArray);
            return local?.DeepClone();
        }

        /// <summary>
        /// The list is this computer's (order and elements), but an object element that matches one on disk keeps that one's extra fields: first a disk element
        /// that is the same except for those fields, then one with the same identity (<see cref="IdentityKeys"/>). An element that matches nothing is taken as is.
        /// </summary>
        static JsonArray OverlayList(JsonArray disk, JsonArray local)
        {
            var unused = disk.OfType<JsonObject>().ToList();
            var result = new JsonArray();
            foreach (var item in local)
            {
                if (item is JsonObject localItem)
                {
                    var match = unused.FirstOrDefault(d => Contains(d, localItem)) ?? unused.FirstOrDefault(d => SameIdentity(d, localItem));
                    if (match != null)
                    {
                        unused.Remove(match);
                        result.Add(Overlay(match, localItem));
                        continue;
                    }
                }
                result.Add(item?.DeepClone());
            }
            return result;
        }

        /// <summary>Every key of <paramref name="part"/> has the same value in <paramref name="whole"/>.</summary>
        static bool Contains(JsonObject whole, JsonObject part) =>
            part.All(p => whole.ContainsKey(p.Key) && Same(whole[p.Key], p.Value));

        static bool SameIdentity(JsonObject a, JsonObject b)
        {
            foreach (var key in IdentityKeys)
            {
                if (!a.ContainsKey(key) || !b.ContainsKey(key)) continue;
                var value = b[key];
                return value is JsonValue && !string.IsNullOrEmpty(value.ToString()) && Same(a[key], value);
            }
            return false;
        }

        static bool Same(JsonNode a, JsonNode b) => (a == null && b == null) || (a != null && b != null && JsonNode.DeepEquals(a, b));
    }
}
