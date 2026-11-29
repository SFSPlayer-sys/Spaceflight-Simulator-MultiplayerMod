using System;
using System.Reflection;
using SFS.Parts.Modules;

namespace MultiplayerSFS.Mod
{
    /// <summary>
    /// Small reflection shims for SFS APIs whose field types changed between 1.5, 1.6 and 1.7.
    /// </summary>
    internal static class GameCompat
    {
        static FieldInfo boosterFuelPercentField;
        static bool boosterFuelPercentChecked;

        public static double GetBoosterFuelPercent(BoosterModule module)
        {
            object reference = GetBoosterFuelPercentReference(module);
            if (reference == null) return 0.0;
            PropertyInfo valueProperty = reference.GetType().GetProperty("Value");
            return valueProperty == null ? 0.0 : Convert.ToDouble(valueProperty.GetValue(reference, null));
        }

        public static void SetBoosterFuelPercent(BoosterModule module, double value)
        {
            object reference = GetBoosterFuelPercentReference(module);
            if (reference == null) return;
            PropertyInfo valueProperty = reference.GetType().GetProperty("Value");
            if (valueProperty == null) return;
            object converted = Convert.ChangeType(value, valueProperty.PropertyType);
            valueProperty.SetValue(reference, converted, null);
        }

        static object GetBoosterFuelPercentReference(BoosterModule module)
        {
            if (module == null) return null;
            if (!boosterFuelPercentChecked)
            {
                boosterFuelPercentChecked = true;
                boosterFuelPercentField = typeof(BoosterModule).GetField("fuelPercent",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }
            return boosterFuelPercentField?.GetValue(module);
        }
    }
}
