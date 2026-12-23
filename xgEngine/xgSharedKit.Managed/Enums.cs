using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace xg
{
    public static class Enums
    {
        // The value's text when it has no field: a combination of flags, or a value the enum doesn't name.
        public static string GetDescription(this Enum value)
        {
            var field = value.GetType().GetField(value.ToString());
            var attribute = field is null ? null : Attribute.GetCustomAttribute(field, typeof(DescriptionAttribute)) as DescriptionAttribute;
            return attribute == null ? value.ToString() : attribute.Description;
        }

        public static T ParseDescription<T>(string description) where T : Enum
        {
            foreach (var field in typeof(T).GetFields())
            {
                var attribute = Attribute.GetCustomAttribute(field, typeof(DescriptionAttribute)) as DescriptionAttribute;
                if (attribute != null && attribute.Description == description)
                    return (T)field.GetValue(null)!;
            }
            throw new ArgumentException($"No enum value with description '{description}' found in {typeof(T)}");
        }

        public static T ParseDescriptionOrDefault<T>(string description, T defaultValue) where T : Enum
        {
            foreach (var field in typeof(T).GetFields())
            {
                var attribute = Attribute.GetCustomAttribute(field, typeof(DescriptionAttribute)) as DescriptionAttribute;
                if (attribute != null && attribute.Description == description)
                    return (T)field.GetValue(null)!;
            }
            return defaultValue;
        }

        public static bool IsDesciptionDefined<T>(string description) where T : Enum
        {
            foreach (var field in typeof(T).GetFields())
            {
                var attribute = Attribute.GetCustomAttribute(field, typeof(DescriptionAttribute)) as DescriptionAttribute;
                if (attribute != null && attribute.Description == description)
                    return true;
            }
            return false;
        }

        public static IEnumerable<T> GetValues<T>() where T : Enum
        {
            return (T[])Enum.GetValues(typeof(T));
        }
    }
}
