namespace Biometricos.ReceptorADMS.Entidades;

// Tabla config_biometricosn (para el Manager: clase = tabla, propiedad = columna)
public class Config_Biometricosn
{
    public int? id_biometrico { get; set; }
    public string? ip_biometrico { get; set; }
    public string? num_serie { get; set; }
    public string? status { get; set; }
    public string? descripcion { get; set; }
}
