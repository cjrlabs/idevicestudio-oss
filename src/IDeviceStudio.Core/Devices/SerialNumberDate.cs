namespace IDeviceStudio.Core.Devices;

/// <summary>
/// Manufacturing week encoded in older Apple serial numbers. Serials since 2021 are random (10 characters) and carry no date.
/// 11 characters (until ~2012): 3rd = last digit of the year, 4th–5th = week.
/// 12 characters (2010–2021): 4th = half year (C/D = 2010, F/G = 2011 …, repeats every 10 years), 5th = week within the half.
/// </summary>
public static class SerialNumberDate
{
    private const string HalfYears = "CDFGHJKLMNPQRSTVWXYZ";
    private const string Weeks = "123456789CDFGHJKLMNPQRTVWXY";

    /// <param name="serial">Never logged.</param>
    /// <param name="releaseYear">First release year of the model; picks the decade.</param>
    /// <returns>Monday of the manufacturing week, or null when the serial carries no date.</returns>
    public static DateOnly? TryDecode(string? serial, int? releaseYear)
    {
        if (serial is null || releaseYear is null)
        {
            return null;
        }

        serial = serial.Trim().ToUpperInvariant();
        int yearDigit;
        int week;
        if (serial.Length == 12)
        {
            var half = HalfYears.IndexOf(serial[3], StringComparison.Ordinal);
            var weekInHalf = Weeks.IndexOf(serial[4], StringComparison.Ordinal);
            if (half < 0 || weekInHalf < 0)
            {
                return null;
            }

            yearDigit = half / 2;
            week = (half % 2 * 26) + weekInHalf + 1;
        }
        else if (serial.Length == 11 && char.IsAsciiDigit(serial[2]) && char.IsAsciiDigit(serial[3]) && char.IsAsciiDigit(serial[4]))
        {
            yearDigit = serial[2] - '0';
            week = ((serial[3] - '0') * 10) + (serial[4] - '0');
        }
        else
        {
            return null;
        }

        if (week is < 1 or > 53)
        {
            return null;
        }

        // Earliest year with that last digit that is not before the year ahead of the release (pre-launch production).
        var year = releaseYear.Value - 1;
        while (year % 10 != yearDigit)
        {
            year++;
        }

        return DateOnly.FromDateTime(System.Globalization.ISOWeek.ToDateTime(year, Math.Min(week, System.Globalization.ISOWeek.GetWeeksInYear(year)), DayOfWeek.Monday));
    }
}
