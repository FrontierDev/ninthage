using UnityEngine;

namespace Game.Client.Rendering
{
    /// <summary>
    /// The world's calendar: eleven months, 296 days, an eight-day week. Erast 1 is midsummer and the depth of winter
    /// falls in Midashan. 296 days is exactly 37 weeks, so every year starts on Er, and exactly four turns of the dawn
    /// moon (74 days) and eight of the dusk moon (37 days), so both moons show the same faces on the same date each year.
    /// </summary>
    public static class WorldCalendar
    {
        public const int DAYS_PER_YEAR = 296;
        public const int DAYS_PER_WEEK = 8;
        public const int MONTHS_PER_YEAR = 11;

        private static readonly string[] MONTH_NAMES =
        {
            "Erast", "Sigashan", "Neldast", "Calenast", "Glawshan", "Midashan",
            "Bortwyl", "Cynwyl", "Nertast", "Losswyl", "Dathashan"
        };

        private static readonly int[] MONTH_DAYS = { 26, 25, 31, 19, 25, 38, 38, 25, 19, 25, 25 };

        private static readonly string[] WEEKDAY_NAMES = { "Er", "Ta", "Ne", "Ca", "Le", "En", "Od", "To" };

        /// <summary>Days in a month (1..11).</summary>
        public static int DaysInMonth(int month)
        {
            return MONTH_DAYS[Mathf.Clamp(month, 1, MONTHS_PER_YEAR) - 1];
        }

        /// <summary>Day of the year (1..296) of a month (1..11) and day of that month, clamped to the month's length.</summary>
        public static int DayOfYear(int month, int day)
        {
            month = Mathf.Clamp(month, 1, MONTHS_PER_YEAR);
            var dayOfYear = Mathf.Clamp(day, 1, MONTH_DAYS[month - 1]);
            for (var m = 1; m < month; m++)
                dayOfYear += MONTH_DAYS[m - 1];
            return dayOfYear;
        }

        /// <summary>The month (1..11) and day of the month of a day of the year (1..296).</summary>
        public static void MonthAndDay(int dayOfYear, out int month, out int day)
        {
            day = (dayOfYear - 1) % DAYS_PER_YEAR;
            if (day < 0)
                day += DAYS_PER_YEAR;
            month = 1;
            while (day >= MONTH_DAYS[month - 1])
            {
                day -= MONTH_DAYS[month - 1];
                month++;
            }
            day++;
        }

        /// <summary>The weekday's short name (Er..To) of a day of the year.</summary>
        public static string Weekday(int dayOfYear)
        {
            var index = (dayOfYear - 1) % DAYS_PER_WEEK;
            return WEEKDAY_NAMES[index < 0 ? index + DAYS_PER_WEEK : index];
        }

        /// <summary>A date as "En, Midashan 22".</summary>
        public static string Format(int dayOfYear)
        {
            MonthAndDay(dayOfYear, out var month, out var day);
            return $"{Weekday(dayOfYear)}, {MONTH_NAMES[month - 1]} {day}";
        }
    }
}
