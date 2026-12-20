namespace Panoramix.Core.Domain;

/// <summary>
/// Interpreta la respuesta de texto de allocate_911/allocatecall.php:
/// <code>id | telefono | persona#u_tel#zona#intentos#fecha#cliente#producto#tiempo | marcacion</code>
/// </summary>
public static class LeadParser
{
    /// <summary>
    /// Devuelve null si no hay registros ("NA", vacio o formato incompleto).
    /// CORRECCION: el original truena con IndexOutOfRange si faltan campos despues de '#'.
    /// </summary>
    public static Lead? TryParse(string? response)
    {
        if (string.IsNullOrWhiteSpace(response)) return null;
        var text = response.Trim();
        if (text == "NA") return null;

        var parts = text.Split('|');
        if (parts.Length < 3) return null;

        var leadId = parts[0].Trim();
        if (leadId.Length == 0) return null;

        var data = parts[2];
        var fields = data.Split('#');
        string Field(int i) => i < fields.Length ? fields[i].Trim() : "";

        return new Lead(
            LeadId: leadId,
            RawPhone: parts[1],
            Solicitud: Field(0),
            UTel: Field(1),
            Zona: Field(2),
            NumCliente: Field(5),
            NumProducto: Field(6),
            Data: data,
            Marcacion: parts.Length > 3 ? parts[3].Trim() : "",
            OutboundTrunk: parts.Length > 3 ? parts[3].Trim().Replace(" ", "") : "");
    }

    /// <summary>
    /// Regla del original (Panoramix 1.5, 17 nov 14):
    /// telefono = ultimos 10 digitos; "01..." = fijo (letra F); "04x..." = celular (tipo de 3 digitos, letra M).
    /// Cualquier otro prefijo: tipo vacio y letra F, igual que el original.
    /// </summary>
    public static PhoneNumber ParsePhone(string raw)
    {
        var clean = (raw ?? "").Trim().Replace(" ", "");
        var number = clean.Length > 10 ? clean[^10..] : clean;

        if (clean.StartsWith("01", StringComparison.Ordinal))
            return new PhoneNumber(number, "01", 'F');

        if (clean.StartsWith("04", StringComparison.Ordinal) && clean.Length >= 3)
            return new PhoneNumber(number, clean[..3], 'M');

        return new PhoneNumber(number, "", 'F');
    }
}
