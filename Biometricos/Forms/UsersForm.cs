using Biometricos.Clases;
using Biometricos.Properties;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml.Linq;
using static System.Windows.Forms.VisualStyles.VisualStyleElement;

namespace Biometricos.Forms
{
    public delegate void MessageEvent(string message);

    public partial class UsersForm : Form
    {
        #region VARIABLES GLOBALES
        public BD bd = new BD();
        private Form1 UserMng;
        public SDKHelper SDK = new SDKHelper();
        public zkemkeeper.CZKEM axCZKEM1 = new zkemkeeper.CZKEM();
        private bool isDeviceConnected = false;
        TerminalForm terminal;
        string id_bio,IP;
        E_Biometricos objEntidad = new E_Biometricos();
        E_Usuarios _Usuarios = new E_Usuarios();
        List<ListViewItem> masterlist;
        string ruta_fotos = @"\\192.9.7.51\Gafetes\fotos\";
        string snPush; // SN del aparato PUSH conectado (null = zkemkeeper o desconectado)
        #endregion

        public UsersForm(Form1 Parent)
        {
            InitializeComponent();
            UserMng = Parent;
            masterlist = new List<ListViewItem>();
        }
        
        private void UsersForm_Load(object sender, EventArgs e)
        {
            cargarCombobox();
            Cursor = Cursors.WaitCursor;
            SDK.sta_SetRTLogListBox(RealTimeEventListBox);
            Cursor = Cursors.Default;
            picFotoEmpleado.Image = Resources.noImage;
            cbFlag.SelectedIndex = 0;
            cbPrivilegio.SelectedIndex = 0;
            cbFingerIndex.SelectedIndex = 6;
        }

        public ListBox RealTimeEventListBox()
        {
            ListBox dtg = lbRTOutputInfo;
            return dtg;
        }

        public void cargarCombobox()
        {
            DataTable dt = bd.D_ListarBiometricos();
            cbBiometricos.DisplayMember = "descripcion";
            cbBiometricos.ValueMember = "id_biometrico";
            cbBiometricos.DataSource = dt;           
        }

        public bool IsDeviceConnected
        {
            get { return isDeviceConnected; }
            set { isDeviceConnected = value;

                if (isDeviceConnected)
                {
                    btnConnect.Text = "DesConectar";
                    btnConnect.Image = Resources.icons8_connected_50;
                    btnConnect.Refresh();
                }
                else
                {
                    btnConnect.Text = "Conectar";
                    btnConnect.Image = Resources.icons8_disconnected_50;
                    btnConnect.Refresh();
                    axCZKEM1.Disconnect();
                }
            }
        }

        private void btnConnect_Click(object sender, EventArgs e)
        {
            // aparato PUSH: se trabaja por el receptor ADMS, sin zkemkeeper
            if (snPush != null)
            {
                DesconectarPush();
                return;
            }
            if (cbBiometricos.SelectedValue != null)
            {
                var push = AparatosPush.Cargar(bd);
                int idBio = Convert.ToInt32(cbBiometricos.SelectedValue);
                if (push.ContainsKey(idBio))
                {
                    ConectarPush(push[idBio]);
                    return;
                }
            }

            Cursor = Cursors.WaitCursor;

            int ret = SDK.sta_ConnectTCP(lbSysOutputInfo, IP,"4370", "0");
            if (ret == 1)
            {
                masterlist.Clear();
                btnConnect.Text = "Desconectar";               
                btnConnect.Refresh();
                SDK.sta_GetAllUserFPInfo(lbSysOutputInfo, PrgSTA, lvUserInfo);
                foreach (ListViewItem originalItem in lvUserInfo.Items)
                {
                    ListViewItem clonedItem = (ListViewItem)originalItem.Clone();
                    masterlist.Add(clonedItem);
                }
                gbUsuario.Visible = true;
                btnConnect.Image = Resources.connected_25px;
                tbNIC.Focus();
                cbBiometricos.Enabled = false;
                btnExcel.Enabled = true;
            }
            else if (ret == -2)
            {
                btnConnect.Text = "Conectar";
                btnConnect.Image = Resources.disconnected_25px;
                btnConnect.Refresh();
                axCZKEM1.Disconnect();
                lvUserInfo.Items.Clear();
                Limpiar();
                gbUsuario.Visible=false;
                lbRTOutputInfo.Items.Clear();
                lbSysOutputInfo.Items.Clear();
                cbBiometricos.Enabled = true;
                btnExcel.Enabled = false;
            }
            Cursor = Cursors.Default;
        }

        //private void DisplayItems()
        //{
        //    lvUserInfo.Items.Clear();
        //    foreach (ListViewItem item in masterlist.Where(lvi => lvi.SubItems[2].Text.ToLower().Contains(tbBuscar.Text.ToLower().Trim())))
        //    {
        //        lvUserInfo.Items.Add(item);
        //    }
        //}

        private void BiometAObjeto()
        {            
            objEntidad.id_biometrico =(int)cbBiometricos.SelectedValue;
        }

        private void tbBuscar_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (char.IsDigit(e.KeyChar))
            {
                lvUserInfo.Items.Clear();
                foreach (ListViewItem item in masterlist.Where(lvi => lvi.Text.ToLower().Contains(tbBuscar.Text.ToLower().Trim())))
                {
                    lvUserInfo.Items.Add(item);
                }
            }
            else
            {
                lvUserInfo.Items.Clear();
                foreach (ListViewItem item in masterlist.Where(lvi => lvi.SubItems[2].Text.ToLower().Contains(tbBuscar.Text.ToLower().Trim())))
                {
                    lvUserInfo.Items.Add(item);
                }
            }
        }

        private void tbBuscar_TextChanged(object sender, EventArgs e)
        {
            //DisplayItems();        
        }

        private void btnCancelar_Click(object sender, EventArgs e)
        {
            Limpiar();   
        }

        public void Limpiar()
        {
            tbNIC.Text = ""; tbNombre.Text = ""; tbApellido.Text = ""; tbMaterno.Text = ""; /*picFotoEmpleado.Image = Resources.no_selfie_50px;*/
            tbNIC.Focus(); tbBuscar.Text = ""; picFotoEmpleado.Image = Resources.noImage;
        }

        private void tbNIC_KeyPress(object sender, KeyPressEventArgs e)
        {
            e.Handled = !char.IsDigit(e.KeyChar) && !char.IsControl(e.KeyChar);
            if (e.KeyChar == (char)Keys.Enter)
            {
                buscarEmpleado();
                btnGuardar.Focus();
            }
        }       
       
        private void TextboxAObjeto()
        {
            //_Usuarios.NIC = tbNIC.Text.ToString();
            //objEntidad.id_biometrico = Convert.ToInt32(tbBiomet.Text.ToString());
            //objEntidad.ip_biometrico = tbIpbiomet.Text.Trim();
            //objEntidad.num_serie = 1;
            //objEntidad.municipio = cbMunicipio.Text.Trim();
            //objEntidad.ubicacion = tbUbicacion.Text.Trim();
            //objEntidad.status = "A";
            //objEntidad.descripcion = tbDescrip.Text.Trim();
            //objEntidad.status_inc = "A";
            
        }

        public void buscarEmpleado()
        {
            string empno="";
            _Usuarios.NIC = tbNIC.Text.ToString();
            DataTable dt = bd.D_BuscarEmp(_Usuarios);
            foreach (DataRow row in dt.Rows)
            {
                tbNombre.Text = row[3].ToString();
                tbApellido.Text = row[1].ToString();
                tbMaterno.Text = row[2].ToString();
                empno= row[0].ToString();
                string imagen = ruta_fotos + empno + ".jpg";
                if (File.Exists(imagen))
                    picFotoEmpleado.Image = Image.FromFile(imagen);
                else
                    picFotoEmpleado.Image = null;
            }            
        }

        private void btnGuardar_Click(object sender, EventArgs e)
        {
            if (snPush != null) { GuardarPush(true); return; }
            System.Windows.Forms.TextBox txtCardnumber=new System.Windows.Forms.TextBox();
            txtCardnumber.Text = "0000";
            System.Windows.Forms.TextBox txtPassword = new System.Windows.Forms.TextBox();
            txtPassword.Text = "1234";
            System.Windows.Forms.TextBox txtNombreCompleto = new System.Windows.Forms.TextBox();
            string nombre=tbNombre.Text.Trim();
            int posicionEspacio = nombre.IndexOf(' ');
            if (posicionEspacio >= 0)
            {
                string resultado = nombre.Substring(0, posicionEspacio);
                txtNombreCompleto.Text = tbApellido.Text.Trim() + " " + tbMaterno.Text.Trim() + " " + resultado.Trim();
            }
            else
                txtNombreCompleto.Text = tbApellido.Text.Trim() + " " + tbMaterno.Text.Trim() + " " + tbNombre.Text.Trim();

            if (tbNIC.Text!="")
            {
                SDK.sta_SetUserInfo(lbSysOutputInfo, tbNIC, txtNombreCompleto, cbPrivilegio, txtCardnumber, txtPassword);
               
                DialogResult dr = MessageBox.Show("Favor de registrar 3 veces la Huella en el dispositivo ", "Registro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (dr == DialogResult.OK)
                {
                    SDK.sta_OnlineEnroll(lbSysOutputInfo, tbNIC, cbFingerIndex, cbFlag);
                    Cursor.Current = Cursors.WaitCursor;
                    try
                    {
                        Thread.Sleep(6000);  // wait for a while
                        DialogResult dr1 =MessageBox.Show("Empleado Capturado Correctamente", "Registro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        if (dr1 == DialogResult.OK)
                            SDK.sta_GetAllUserFPInfo(lbSysOutputInfo, PrgSTA, lvUserInfo);
                    }
                    finally
                    {
                        Limpiar();
                        Cursor.Current = Cursors.Default;
                    }
                }
            }
            else
                MessageBox.Show("Ingrese Numero de Credencial para Enrolar");
        }

        private void lvUserInfo_Click(object sender, EventArgs e)
        {
            ListViewItem selectedItem = lvUserInfo.SelectedItems[0];
            tbNIC.Text = selectedItem.Text;
            buscarEmpleado();
        }

        private void tbNIC_KeyDown(object sender, KeyEventArgs e)
        {
        }

        private void btnBorrar_Click(object sender, EventArgs e)
        {
            if (snPush != null) { BorrarPush(); return; }
            if (lvUserInfo.SelectedItems.Count > 0)
            {
                ListViewItem selectedItem = lvUserInfo.SelectedItems[0];
                System.Windows.Forms.ComboBox cbUserID2 = new System.Windows.Forms.ComboBox();
                cbUserID2.Text = selectedItem.Text;
                System.Windows.Forms.ComboBox cbBackupDE = new System.Windows.Forms.ComboBox();
                cbBackupDE.Text = "12";
                DialogResult dr = MessageBox.Show("Desea Borrar el Empleado seleccionado?", "Confirmacion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (dr == DialogResult.Yes)
                {
                    if (tbNIC.Text != "")
                    {
                        try
                        {
                            int result = SDK.sta_DeleteEnrollData(lbSysOutputInfo, cbUserID2, cbBackupDE);                           
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(ex.Message);
                        }
                        MessageBox.Show("Empleado Borrado");
                        Limpiar();
                        SDK.sta_GetAllUserFPInfo(lbSysOutputInfo, PrgSTA, lvUserInfo);
                    }
                }
            }
            else
                MessageBox.Show("Seleccione Empleado A Borrar");
        }

        private void btnEditarUsuario_Click(object sender, EventArgs e)
        {
            if (snPush != null) { GuardarPush(false); return; }
            System.Windows.Forms.TextBox txtCardnumber = new System.Windows.Forms.TextBox();
            txtCardnumber.Text = "0000";
            System.Windows.Forms.TextBox txtPassword = new System.Windows.Forms.TextBox();
            txtPassword.Text = "1234";
            System.Windows.Forms.TextBox txtNombreCompleto = new System.Windows.Forms.TextBox();
            string nombre = tbNombre.Text.Trim();
            int posicionEspacio = nombre.IndexOf(' ');
            if (posicionEspacio >= 0)
            {
                string resultado = nombre.Substring(0, posicionEspacio);
                txtNombreCompleto.Text = tbApellido.Text.Trim() + " " + tbMaterno.Text.Trim() + " " + resultado.Trim();
            }
            else
                txtNombreCompleto.Text = tbApellido.Text.Trim() + " " + tbMaterno.Text.Trim() + " " + tbNombre.Text.Trim();

            if (tbNIC.Text != "")
            {
                try
                {
                    int result = SDK.sta_SetUserInfo(lbSysOutputInfo, tbNIC, txtNombreCompleto, cbPrivilegio, txtCardnumber, txtPassword);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
                MessageBox.Show("Se Edito La Informacion Del Empleado Seleccionado ");
                Limpiar();
                SDK.sta_GetAllUserFPInfo(lbSysOutputInfo, PrgSTA, lvUserInfo);
            }
            else
                MessageBox.Show("Seleccione Empleado Para Editar Su Informacion");
        }

        private void btnExcel_Click(object sender, EventArgs e)
        {
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Filter = "CSV files (*.csv)|*.csv";
                sfd.Title = "Exportar Información ";
                sfd.FileName = "";

                if (sfd.ShowDialog() == DialogResult.OK)
                {
                    try
                    {
                        ExportListViewToCSV(lvUserInfo, sfd.FileName, cbBiometricos);
                        MessageBox.Show("Archivo creado correctamente!", "", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show($"Error al exportar la información: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        private void cbBiometricos_SelectedIndexChanged(object sender, EventArgs e)
        {
            BiometAObjeto();
            if (cbBiometricos.SelectedIndex == -1)
                id_bio = string.Empty;            
            else
                IP= bd.D_ObtenerIP(objEntidad);            
        }

        #region APARATOS PUSH (por el receptor ADMS)

        private async void ConectarPush(string sn)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                snPush = sn;
                await RefrescarPush(true);
                btnConnect.Text = "Desconectar";
                btnConnect.Image = Resources.connected_25px;
                btnConnect.Refresh();
                gbUsuario.Visible = true;
                cbBiometricos.Enabled = false;
                btnExcel.Enabled = true;
                tbNIC.Focus();
            }
            catch (Exception ex)
            {
                snPush = null;
                MessageBox.Show("No se pudo comunicar con el receptor ADMS:\n" + ex.Message, "Biometrico PUSH",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void DesconectarPush()
        {
            snPush = null;
            btnConnect.Text = "Conectar";
            btnConnect.Image = Resources.disconnected_25px;
            btnConnect.Refresh();
            lvUserInfo.Items.Clear();
            masterlist.Clear();
            Limpiar();
            gbUsuario.Visible = false;
            lbRTOutputInfo.Items.Clear();
            lbSysOutputInfo.Items.Clear();
            cbBiometricos.Enabled = true;
            btnExcel.Enabled = false;
        }

        // Pide la lista al aparato (si consultar) y la muestra
        private async Task RefrescarPush(bool consultar)
        {
            if (consultar)
            {
                int id = await AparatosPush.ConsultarUsuariosAsync(snPush);
                string r = await AparatosPush.EsperarAsync(snPush, id, 25);
                if (r != "OK")
                {
                    await AparatosPush.CancelarAsync(snPush, id);
                    lbSysOutputInfo.Items.Add("El aparato no respondió la consulta (" + r + "), se muestra la última lista conocida");
                }
            }

            var usuarios = await AparatosPush.UsuariosAsync(snPush);
            lvUserInfo.Items.Clear();
            masterlist.Clear();
            lvUserInfo.BeginUpdate();
            foreach (var u in usuarios)
            {
                // mismas columnas que zkemkeeper: credencial, habilitado, nombre, tarjeta, contraseña, dedo, flag, huella, rol
                var item = new ListViewItem(u.Pin);
                item.SubItems.Add("true");
                item.SubItems.Add(u.Nombre);
                item.SubItems.Add(u.Tarjeta);
                item.SubItems.Add("");
                item.SubItems.Add(string.Join(",", u.Huellas));
                item.SubItems.Add("");
                var bio = new List<string>();
                if (u.Huellas.Count > 0) bio.Add("Huella");
                if (u.Rostro) bio.Add("Rostro");
                item.SubItems.Add(bio.Count > 0 ? string.Join(" y ", bio) : "(sin captura)");
                item.SubItems.Add(u.Privilegio.ToString());
                lvUserInfo.Items.Add(item);
                masterlist.Add((ListViewItem)item.Clone());
            }
            lvUserInfo.EndUpdate();
            lbSysOutputInfo.Items.Add("Usuarios en el aparato: " + usuarios.Count);
        }

        // Mismo formato de nombre que zkemkeeper: apellidos + primer nombre
        private string NombreParaAparato()
        {
            string nombre = tbNombre.Text.Trim();
            int espacio = nombre.IndexOf(' ');
            string primero = espacio >= 0 ? nombre.Substring(0, espacio) : nombre;
            return (tbApellido.Text.Trim() + " " + tbMaterno.Text.Trim() + " " + primero.Trim()).Trim();
        }

        // Alta o edición; con capturar = true también pone al aparato a capturar la huella
        private async void GuardarPush(bool capturar)
        {
            string nic = tbNIC.Text.Trim();
            if (nic == "")
            {
                MessageBox.Show(capturar ? "Ingrese Numero de Credencial para Enrolar" : "Seleccione Empleado Para Editar Su Informacion");
                return;
            }

            // El ID del aparato es el número de credencial: debe existir en nrhempleados
            _Usuarios.NIC = nic;
            if (bd.D_BuscarEmp(_Usuarios).Rows.Count == 0)
            {
                MessageBox.Show("El numero de credencial " + nic + " no existe en el catalogo de empleados.", "Enrolamiento",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (tbNombre.Text.Trim() == "") buscarEmpleado();

            Cursor = Cursors.WaitCursor;
            try
            {
                int pri = cbPrivilegio.SelectedIndex == 1 ? 14 : 0;
                int id = await AparatosPush.AltaUsuarioAsync(snPush, nic, NombreParaAparato(), pri);
                string r = await AparatosPush.EsperarAsync(snPush, id, 20);
                if (r != "OK")
                {
                    MessageBox.Show(r == "Error"
                        ? "El aparato rechazo el alta del empleado."
                        : "El aparato no respondio. El alta quedo pendiente y se aplicara cuando el aparato se conecte.",
                        "Enrolamiento", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    await RefrescarPush(false);
                    return;
                }

                if (!capturar)
                    MessageBox.Show("Se Edito La Informacion Del Empleado Seleccionado ");
                else
                {
                    int dedo = cbFingerIndex.SelectedIndex >= 0 ? cbFingerIndex.SelectedIndex : 6;
                    int idc = await AparatosPush.CapturaAsync(snPush, nic, "huella", dedo);
                    MessageBox.Show("Favor de registrar 3 veces la Huella en el dispositivo ", "Registro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    string rc = await AparatosPush.EsperarAsync(snPush, idc, 60);
                    if (rc == "OK")
                        MessageBox.Show("Empleado Capturado Correctamente", "Registro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    else
                    {
                        if (rc != "Error") await AparatosPush.CancelarAsync(snPush, idc);
                        MessageBox.Show("El empleado quedo dado de alta, pero el aparato no confirmo la captura.\n" +
                            "Registre la huella o el rostro en el aparato: Usuarios > buscar " + nic + " > Editar.",
                            "Registro", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }

                Limpiar();
                await RefrescarPush(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show("No se pudo comunicar con el receptor ADMS:\n" + ex.Message);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private async void BorrarPush()
        {
            if (lvUserInfo.SelectedItems.Count == 0)
            {
                MessageBox.Show("Seleccione Empleado A Borrar");
                return;
            }
            string pin = lvUserInfo.SelectedItems[0].Text;
            DialogResult dr = MessageBox.Show("Desea Borrar el Empleado " + pin + " del biometrico (con sus huellas y rostro)?", "Confirmacion",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (dr != DialogResult.Yes) return;

            Cursor = Cursors.WaitCursor;
            try
            {
                int id = await AparatosPush.BajaUsuarioAsync(snPush, pin);
                string r = await AparatosPush.EsperarAsync(snPush, id, 20);
                MessageBox.Show(r == "OK" ? "Empleado Borrado"
                    : r == "Error" ? "El aparato rechazo el borrado."
                    : "El aparato no respondio. El borrado quedo pendiente y se aplicara cuando el aparato se conecte.");
                Limpiar();
                await RefrescarPush(r == "OK");
            }
            catch (Exception ex)
            {
                MessageBox.Show("No se pudo comunicar con el receptor ADMS:\n" + ex.Message);
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        #endregion

        public static void ExportListViewToCSV(System.Windows.Forms.ListView listView, string filePath, System.Windows.Forms.ComboBox cbBiometricos)
        {
            StringBuilder sb = new StringBuilder();

            // Obtener el nombre del biométrico seleccionado (una sola vez, fuera del loop)
            string biometricoNombre = cbBiometricos.SelectedItem != null ? cbBiometricos.GetItemText(cbBiometricos.SelectedItem) : "";

            // 1. Exportar Encabezados de Columnas
            for (int i = 0; i < listView.Columns.Count; i++)
            {
                sb.Append(EscapeCSV(listView.Columns[i].Text));
                sb.Append(",");   // <-- SIEMPRE agrega coma, sin condicional
            }
            sb.Append(EscapeCSV("Biometrico"));
            sb.AppendLine();

            // 2. Exportar renglones con información
            foreach (ListViewItem item in listView.Items)
            {
                for (int i = 0; i < listView.Columns.Count; i++)
                {
                    string text = i < item.SubItems.Count ? item.SubItems[i].Text : "";
                    sb.Append(EscapeCSV(text));
                    sb.Append(",");   // <-- SIEMPRE agrega coma, sin condicional
                }
                sb.Append(EscapeCSV(biometricoNombre));
                sb.AppendLine();
            }

            // 3. Guardar archivo
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        // Helper method to escape commas, quotes, and newlines
        private static string EscapeCSV(string data)
        {
            if (string.IsNullOrEmpty(data)) return "";

            if (data.Contains(",") || data.Contains("\"") || data.Contains("\r") || data.Contains("\n"))
            {
                return $"\"{data.Replace("\"", "\"\"")}\"";
            }
            return data;
        }
    }
}
