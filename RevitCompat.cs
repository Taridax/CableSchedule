using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using System.Collections.Generic;

namespace СableSchedule
{
    /// <summary>
    /// Совместимость между версиями Revit.
    ///
    /// Каждая конфигурация сборки определяет одну константу:
    ///   REVIT_2019 / REVIT_2020 / ... / REVIT_2024 / REVIT_2025 / REVIT_2026 / REVIT_2027
    ///
    /// ┌─────────────────────┬─────────────────────────────┬──────────────────────────────────┐
    /// │ Что меняется        │ Revit 2019–2020             │ Revit 2021–2027                  │
    /// ├─────────────────────┼─────────────────────────────┼──────────────────────────────────┤
    /// │ Единицы длины       │ DisplayUnitType.DUT_*       │ UnitTypeId.*                     │
    /// │ Тип поля схемы      │ .SetUnitType(UnitType.UT_…) │ .SetSpec(SpecTypeId.…)           │
    /// │ ElementId.Value     │ нет (только IntegerValue)   │ IntegerValue (deprecated)        │
    /// │ .NET runtime        │ .NET Framework 4.8          │ 4.8 (2021–2024) / 8.0 (2025–27)  │
    /// └─────────────────────┴─────────────────────────────┴──────────────────────────────────┘
    /// </summary>
    internal static class RevitCompat
    {
        // ── Конвертация единиц (internal Revit → мм / м) ────────────────────────────

        public static double ToMillimeters(double internalValue)
        {
#if REVIT_2019 || REVIT_2020
            return UnitUtils.ConvertFromInternalUnits(internalValue, DisplayUnitType.DUT_MILLIMETERS);
#else
            return UnitUtils.ConvertFromInternalUnits(internalValue, UnitTypeId.Millimeters);
#endif
        }

        public static double ToMeters(double internalValue)
        {
#if REVIT_2019 || REVIT_2020
            // DUT_DECIMAL_METERS отсутствует в 2019/2020 — используем DUT_METERS
            return UnitUtils.ConvertFromInternalUnits(internalValue, DisplayUnitType.DUT_METERS);
#else
            return UnitUtils.ConvertFromInternalUnits(internalValue, UnitTypeId.Meters);
#endif
        }

        // ── SchemaBuilder: задать единицы длины для поля ────────────────────────────

        /// <summary>
        /// Вызывайте вместо .SetSpec(SpecTypeId.Length) / .SetUnitType(UnitType.UT_Length).
        /// Работает для полей типа double, XYZ и массивов.
        /// </summary>
        public static FieldBuilder SetLengthSpec(FieldBuilder fieldBuilder)
        {
#if REVIT_2019 || REVIT_2020
            return fieldBuilder.SetUnitType(UnitType.UT_Length);
#else
            return fieldBuilder.SetSpec(SpecTypeId.Length);
#endif
        }

        // ── Entity.Get ───────────────────────────────────────────────────────────────

        public static double GetDoubleMm(Entity entity, string fieldName)
        {
#if REVIT_2019 || REVIT_2020
            return entity.Get<double>(fieldName, DisplayUnitType.DUT_MILLIMETERS);
#else
            return entity.Get<double>(fieldName, UnitTypeId.Millimeters);
#endif
        }

        public static IList<XYZ> GetXyzListMm(Entity entity, string fieldName)
        {
#if REVIT_2019 || REVIT_2020
            return entity.Get<IList<XYZ>>(fieldName, DisplayUnitType.DUT_MILLIMETERS);
#else
            return entity.Get<IList<XYZ>>(fieldName, UnitTypeId.Millimeters);
#endif
        }

        public static IList<double> GetDoubleListMm(Entity entity, string fieldName)
        {
#if REVIT_2019 || REVIT_2020
            return entity.Get<IList<double>>(fieldName, DisplayUnitType.DUT_MILLIMETERS);
#else
            return entity.Get<IList<double>>(fieldName, UnitTypeId.Millimeters);
#endif
        }

        // ── Entity.Set ───────────────────────────────────────────────────────────────

        public static void SetDoubleMm(Entity entity, Field field, double valueMm)
        {
#if REVIT_2019 || REVIT_2020
            entity.Set<double>(field, valueMm, DisplayUnitType.DUT_MILLIMETERS);
#else
            entity.Set<double>(field, valueMm, UnitTypeId.Millimeters);
#endif
        }

        public static void SetXyzListMm(Entity entity, Field field, IList<XYZ> values)
        {
#if REVIT_2019 || REVIT_2020
            entity.Set<IList<XYZ>>(field, values, DisplayUnitType.DUT_MILLIMETERS);
#else
            entity.Set<IList<XYZ>>(field, values, UnitTypeId.Millimeters);
#endif
        }

        public static void SetDoubleListMm(Entity entity, Field field, IList<double> values)
        {
#if REVIT_2019 || REVIT_2020
            entity.Set<IList<double>>(field, values, DisplayUnitType.DUT_MILLIMETERS);
#else
            entity.Set<IList<double>>(field, values, UnitTypeId.Millimeters);
#endif
        }

        // ── ElementId helpers ────────────────────────────────────────────────────────

        /// <summary>
        /// Числовой идентификатор категории элемента для сравнения с (int)BuiltInCategory.
        ///
        /// Revit 2019–2024: ElementId.IntegerValue (в 2021–2024 помечен устаревшим, но существует).
        /// Revit 2025+:     IntegerValue удалён — используем ElementId.Value (long → int).
        /// </summary>
        public static int GetCategoryId(Element elem)
        {
            var id = elem?.Category?.Id;
            if (id == null) return int.MinValue;
#if REVIT_2025 || REVIT_2026 || REVIT_2027
            return (int)id.Value;
#else
#pragma warning disable CS0618
            return id.IntegerValue;
#pragma warning restore CS0618
#endif
        }
    }
}
