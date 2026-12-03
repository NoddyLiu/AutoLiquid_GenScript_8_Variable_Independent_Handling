using AutoLiquid_GenScript_8_Variable_Independent_Handling.EntityCommon;
using AutoLiquid_GenScript_8_Variable_Independent_Handling.EntityJson;
using AutoLiquid_GenScript_8_Variable_Independent_Handling.UserControls;
using AutoLiquid_GenScript_8_Variable_Independent_Handling.Utils;
using AutoLiquid_GenScript_8_Variable_Independent_Handling.Window;
using AutoLiquid_Library.Comm;
using AutoLiquid_Library.Enum;
using AutoLiquid_Library.Exceptions;
using AutoLiquid_Library.Utils;
using AutoUpdaterDotNET;
using DAERun;
using DAERun.CallBack;
using MahApps.Metro.Controls;
using Microsoft.Win32;
using Newtonsoft.Json;
using Serilog;
using Spire.Xls;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Xml.Serialization;
using static System.Windows.Forms.VisualStyles.VisualStyleElement;
using ConstantsUtils = AutoLiquid_GenScript_8_Variable_Independent_Handling.Utils.ConstantsUtils;
using ControlTemplate = AutoLiquid_GenScript_8_Variable_Independent_Handling.UserControls.ControlTemplate;
using DataHelper = AutoLiquid_Library.Utils.DataHelper;
using Path = System.IO.Path;
using Position = AutoLiquid_GenScript_8_Variable_Independent_Handling.EntityJson.Position;
using Timer = System.Timers.Timer;

namespace AutoLiquid_GenScript_8_Variable_Independent_Handling
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : MetroWindow
    {
        public static MainWindow mMainWindow;

        // 机器当前状态
        private ERunStatus mRunStatus = ERunStatus.Initializing;

        // 所有任务名称
        private List<string> excelFilesNameList;
        // 导入的任务名称
        private string excelFilesNameImported;

        // 程序是否运行中（包括运行中和停止两种情况）
        public bool isRunning;

        // 运行弹出框可拖拽
        private Point loadingStartPoint;
        private Vector loadingStartOffset;

        // 移液指令信息
        private List<Seq> seqList = new List<Seq>();

        // 枪头盘位（key：所在盘位index）
        public static Dictionary<int, ControlTemplateTip> tipTemplateDict = new Dictionary<int, ControlTemplateTip>();
        // 跨轮次保留的枪头盒状态（key：盘位index）
        // 用于第2轮及以后复用上一轮剩余枪头，避免重新渲染时状态丢失
        private Dictionary<int, ControlTemplateTip> tipTemplatePersistDict = new Dictionary<int, ControlTemplateTip>();

        // 源盘盘位（key：所在盘位index）
        public static Dictionary<int, ControlTemplateCommon> sourceTemplateDict =
            new Dictionary<int, ControlTemplateCommon>();

        // 靶盘盘位（key：所在盘位index）
        public static Dictionary<int, ControlTemplateCommon> targetTemplateDict =
            new Dictionary<int, ControlTemplateCommon>();

        // 可用盘位
        private List<Grid> templateCanUse = new List<Grid>();

        /**
         * 紧急状态
         */
        // 当前指令是否被急停拦截了
        public static bool mIsEmergencyStopIntercept;
        // 紧急停止是否再次关闭
        public static bool mIsEmergencyStopClosedAgain;
        // 急停最后一条拦截的指令
        public static string mEmergencyStopLastCmd = "";

        // 串口通信
        private SerialPort mSerialPort;

        // 窗体右上角关闭按钮是否可用
        private bool mWindowCloseDisable = false;

        // 网络连接定时器（每n小时发送一个xs0指令，避免断开连接。运行期间不发送）
        private System.Timers.Timer connectTimer;

        public MainWindow()
        {
            InitializeComponent();

            this.Loaded += OnLoaded;
            this.Closing += OnClosing;
            this.Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs routedEventArgs)
        {
            mMainWindow = this;

            // 加载所有参数
            if (!ParamsHelper.LoadAllParams())
                MessageBox.Show((string)this.FindResource("Prompt_Params_Parse_Error_Check_Log_For_Help"));

            // 网络通信
            CanNet();

            // 初始化控件
            InitWidget();

            // 控件事件
            ControlEvent();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            e.Cancel = mWindowCloseDisable;
        }

        private void OnClosed(object sender, EventArgs eventArgs)
        {
            if (ParamsHelper.IO.DoorAvailable)
                // 关闭开门停止功能
                CmdHelper.DoorStopClose(false);
            if (ParamsHelper.IO.EmergencyStopAvailable)
                // 关闭紧急停止功能
                CmdHelper.EmergencyStopClose(false);

            if (ParamsHelper.IO.SerialPortAvailable)
            {
                if (mSerialPort != null && mSerialPort.IsOpen)
                    mSerialPort.Close();
            }

            CmdHelper.frmDAE.Disconnect();
            CmdHelper.frmDAE.Close();

            connectTimer?.Close();
        }

        /// <summary>
        /// 设置网络通信
        /// </summary>
        private void CanNet()
        {
            if (!NetUtils.TestNet(ParamsHelper.IO.IP))
            {
                MessageBox.Show((string)this.FindResource("Prompt_Host_Disconnect_Pls_Check_Again"));
                SetLoadingStatus(ERunStatus.Stop);
                // 打开红指示灯
                if (ParamsHelper.IO.WarningLightAvailable)
                    CmdHelper.WarningLightOn(EWarningLight.Red, false);
                return;
            }

            CmdHelper.frmDAE.isCanNetSuccess = true;
            CmdHelper.frmDAE.IsShowFormTip = false;
            try
            {
                SetLoadingStatus(ERunStatus.Initializing);

                // 定时器
                Timer();

                BackgroundProcess.RunAsync(() => CmdHelper.InitMachineAndEasy2Put(false, true), delegate (object returnResult)
                {
                    SetLoadingStatus(ERunStatus.Stop);
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show((string)this.FindResource("Prompt_Init_Error_Pls_Check_Again"));
                LogHelper.Error(ex.StackTrace);
                SetLoadingStatus(ERunStatus.Stop);
                // 打开红指示灯
                if (ParamsHelper.IO.WarningLightAvailable)
                    CmdHelper.WarningLightOn(EWarningLight.Red, false);
            }
        }

        /// <summary>
        /// 定时器
        /// </summary>
        private void Timer()
        {
            // 网络连接定时器
            connectTimer = new System.Timers.Timer();
            connectTimer.Interval = 60 * 60 * 1000 * 0.5; // 半小时
            connectTimer.Elapsed += new System.Timers.ElapsedEventHandler(ConnectTimer);
            connectTimer.AutoReset = true;
            connectTimer.Enabled = true;
        }

        public void ConnectTimer(object source, System.Timers.ElapsedEventArgs e)
        {
            if (mRunStatus == ERunStatus.Pause || mRunStatus == ERunStatus.Stop || mRunStatus == ERunStatus.Countdown)
            {
                LogHelper.Info((string)Application.Current.FindResource("Prompt_Connect_Check"), "");
                CmdHelper.Xs(0, 0);
            }
        }

        /// <summary>
        /// 设置loading框状态
        /// </summary>
        /// <param name="status"></param>
        /// <param name="needControlIO">控制IO</param>
        public void SetLoadingStatus(ERunStatus status, bool needControlIO = true)
        {
            switch (status)
            {
                case ERunStatus.Initializing:
                    if (needControlIO)
                    {
                        // 关闭开门停止功能
                        if (ParamsHelper.IO.DoorAvailable)
                            CmdHelper.DoorStopClose(false);
                        // 关闭紧急停止功能
                        if (ParamsHelper.IO.EmergencyStopAvailable)
                            CmdHelper.EmergencyStopClose(false);
                    }

                    this.LayoutRunningLoading.Visibility = Visibility.Visible;
                    mWindowCloseDisable = true;
                    this.ProgressRingLoading.Visibility = Visibility.Visible;
                    this.LabelPrompt.Content = (string)this.FindResource("Prompt_Initializing");
                    this.DockPanelAllBtn.Visibility = Visibility.Collapsed;
                    this.StackPanelIntervalRemain.Visibility = Visibility.Collapsed;

                    // 按钮不可用
                    MainUiButtonAvailable(false);

                    CmdHelper.isManualPause = false;
                    CmdHelper.isManualStop = false;
                    isRunning = false;
                    break;
                case ERunStatus.Pause:
                    this.LayoutRunningLoading.Visibility = Visibility.Visible;
                    mWindowCloseDisable = true;
                    this.ProgressRingLoading.Visibility = Visibility.Collapsed;
                    this.LabelPrompt.Content = (string)this.FindResource("Prompt_Manual_Pause");
                    this.BtnPause.Visibility = Visibility.Collapsed;
                    this.StackPanelStopOrContinue.Visibility = Visibility.Visible;

                    // 按钮不可用
                    MainUiButtonAvailable(false);

                    // 更新运行进度条
                    this.ControlProgressBar.SetProgressBar(ERunStatus.Pause);

                    CmdHelper.isManualPause = true;
                    CmdHelper.isManualStop = false;
                    isRunning = true;

                    // 以下代码一定要放在isManualPause和isManualStop下面，避免线程冲突同时下发指令导致下位机指令被冲
                    if (needControlIO)
                    {
                        // 打开指示黄灯
                        if (ParamsHelper.IO.WarningLightAvailable)
                        {
                            CmdHelper.ResetAllWarningLight(false);
                            Thread.Sleep(30);
                            CmdHelper.WarningLightOn(EWarningLight.Yellow, false);
                        }
                    }
                    break;
                case ERunStatus.Stop:
                    if (needControlIO)
                    {
                        // 关闭开门停止功能
                        if (ParamsHelper.IO.DoorAvailable)
                            CmdHelper.DoorStopClose(false);
                        // 关闭紧急停止功能
                        if (ParamsHelper.IO.EmergencyStopAvailable)
                            CmdHelper.EmergencyStopClose(false);

                        // 关闭指示灯
                        if (ParamsHelper.IO.WarningLightAvailable)
                            CmdHelper.ResetAllWarningLight(false);

                        // 关闭风扇
                        if (ParamsHelper.IO.FanAvailable)
                            CmdHelper.FanClose(false);
                    }

                    this.LayoutRunningLoading.Visibility = Visibility.Collapsed;
                    mWindowCloseDisable = false;

                    // 按钮可用
                    MainUiButtonAvailable(true);

                    // 更新运行进度条
                    this.ControlProgressBar.SetProgressBar(ERunStatus.Stop);

                    CmdHelper.isManualPause = true;
                    CmdHelper.isManualStop = true;
                    isRunning = false;
                    break;
                case ERunStatus.Continue:
                case ERunStatus.Running:
                    // 继续
                    if (status == ERunStatus.Continue)
                        // 更新运行进度条
                        this.ControlProgressBar.SetProgressBar(ERunStatus.Continue);
                    // 运行
                    else
                    {
                        // 更新运行进度条
                        this.ControlProgressBar.SetProgressBar(0.0);
                        this.ControlProgressBar.SetProgressBar(ERunStatus.Running);

                        this.StackPanelIntervalRemain.Visibility = Visibility.Collapsed;
                    }

                    if (needControlIO)
                    {
                        // 打开指示绿灯
                        if (ParamsHelper.IO.WarningLightAvailable)
                        {
                            CmdHelper.ResetAllWarningLight(false);
                            Thread.Sleep(30);
                            CmdHelper.WarningLightOn(EWarningLight.Green, false);
                        }

                        if (status == ERunStatus.Running)
                        {
                            // 打开开门停止功能
                            if (ParamsHelper.IO.DoorAvailable)
                                CmdHelper.DoorStopOpen(false);
                            // 打开紧急停止功能
                            if (ParamsHelper.IO.EmergencyStopAvailable)
                                CmdHelper.EmergencyStopOpen(false);

                            // 打开风扇
                            if (ParamsHelper.IO.FanAvailable)
                                CmdHelper.FanOpen(false);
                        }
                    }

                    this.LayoutRunningLoading.Visibility = Visibility.Visible;
                    mWindowCloseDisable = true;
                    this.ProgressRingLoading.Visibility = Visibility.Visible;
                    this.LabelPrompt.Content = (string)this.FindResource("Prompt_Running_Pls_Wait");
                    this.DockPanelAllBtn.Visibility = Visibility.Visible;
                    this.BtnPause.Visibility = Visibility.Visible;
                    this.StackPanelStopOrContinue.Visibility = Visibility.Collapsed;

                    // 按钮不可用
                    MainUiButtonAvailable(false);

                    CmdHelper.isManualPause = false;
                    CmdHelper.isManualStop = false;
                    isRunning = true;
                    break;
            }

            mRunStatus = status;
        }

        /// <summary>
        /// 根目录读取Excel
        /// </summary>
        private void ReadExcelFromRootPath()
        {
            string rootPath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            excelFilesNameList = Directory.EnumerateFiles(rootPath, "*.*", SearchOption.TopDirectoryOnly)
                .Where(s => s.IndexOfAny(new char[] { '~', '$' }) < 0 && (s.EndsWith(".xlsx") || s.EndsWith(".xls"))).Select(Path.GetFileName).OrderBy(f => f).ToList();


            // 如果只有一个excel文件，默认自动导入
            var excelFilesNameListCount = excelFilesNameList.Count();
            if (excelFilesNameListCount == 1)
            {
                excelFilesNameImported = excelFilesNameList.ElementAt(0);
                var filePath = rootPath + @"\" + excelFilesNameImported;
                BackgroundProcess.RunAsync(() => ParseDataFromExcel(filePath), delegate (object returnResult)
                {
                });
            }

            // 生成任务栏
            for (var i = 0; i < excelFilesNameListCount; i++)
            {
                var fileName = excelFilesNameList.ElementAt(i);
                var menuItem = new MenuItem { Header = Path.GetFileNameWithoutExtension(fileName) };
                menuItem.Click += (sender, args) =>
                {
                    excelFilesNameImported = fileName;
                    ImportExcel(rootPath + @"\" + fileName);
                };
                this.MenuItemTask.Items.Add(menuItem);
            }
        }

        /// <summary>
        /// 显示窗体标题
        /// </summary>
        public void InitWindowTitle()
        {
            var head1ChannelStr = "";
            var head1VariableStr = "";
            var head1RangeStr = "";
            var head2ChannelStr = "";
            var head2RangeStr = "";

            // 移液头1
            if (ParamsHelper.HeadList[0].IsVariable)
                head1VariableStr = (string)mMainWindow.FindResource("VariableDistance");
            var channel = ParamsHelper.HeadList[0].ChannelRow * ParamsHelper.HeadList[0].ChannelCol;
            if (channel == 1)
            {
                if (!ParamsHelper.HeadList[1].Available)
                    head1ChannelStr = (string)mMainWindow.FindResource("SingleChannel");
                else
                    head1ChannelStr = "1";
            }
            else
                head1ChannelStr = channel + (string)mMainWindow.FindResource("Channel");
            head1RangeStr = (int)ParamsHelper.HeadList[0].HeadLiquidRange + (string)mMainWindow.FindResource("Ul");

            // 移液头2
            if (ParamsHelper.HeadList[1].Available)
            {
                channel = ParamsHelper.HeadList[1].ChannelRow * ParamsHelper.HeadList[1].ChannelCol;
                head2ChannelStr = "+" + channel + (string)mMainWindow.FindResource("Channel");
                head2RangeStr = "+" + (int)ParamsHelper.HeadList[1].HeadLiquidRange + (string)mMainWindow.FindResource("Ul");
            }

            mMainWindow.Title = head1ChannelStr + head1VariableStr + head2ChannelStr + (string)mMainWindow.FindResource("LiquidWorkstation") + " --- " + head1RangeStr + head2RangeStr;
        }

        /// <summary>
        /// 主界面按钮是否可点击
        /// </summary>
        /// <param name="available"></param>
        private void MainUiButtonAvailable(bool available)
        {
            this.MenuBar.IsEnabled = available;
            this.GridTemplateContainer.IsEnabled = available;
            this.BottomBar.IsEnabled = available;
        }

        /// <summary>
        /// 弹出框控制按钮是否可点击
        /// </summary>
        /// <param name="available"></param>
        private void DockPanelAllBtnAvailable(bool available)
        {
            this.DockPanelAllBtn.IsEnabled = available;
        }

        private void InitWidget()
        {
            ViewUtils.ShowLogo(this);

            // 权限是否启用
            if (!ParamsHelper.Permission.Available)
                this.MenuItemPermission.Visibility = Visibility.Collapsed;

            /**
             * 添加可用盘位
             */
            // 动态生成盘位分布
            var rowCount = ParamsHelper.Layout.RowCount;
            var colCount = ParamsHelper.Layout.ColCount;
            for (var row = 0; row < rowCount * ConstantsUtils.TemplateOccupyGridSpan; row++)
            {
                this.GridTemplateContainerOnlyNumber.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                this.GridTemplateContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            }
            for (var col = 0; col < colCount * ConstantsUtils.TemplateOccupyGridSpan; col++)
            {
                this.GridTemplateContainerOnlyNumber.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                this.GridTemplateContainer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (var row = 0; row < rowCount; row++)
            {
                for (var col = 0; col < colCount; col++)
                {
                    var templateIndex = col + row * colCount;

                    // 只显示盘符的盘位
                    var templateOnlyNum = new ControlTemplateOnlyNumber(templateIndex);
                    Grid.SetRow(templateOnlyNum, row * ConstantsUtils.TemplateOccupyGridSpan);
                    Grid.SetRowSpan(templateOnlyNum, ConstantsUtils.TemplateOccupyGridSpan);
                    Grid.SetColumn(templateOnlyNum, col * ConstantsUtils.TemplateOccupyGridSpan);
                    Grid.SetColumnSpan(templateOnlyNum, ConstantsUtils.TemplateOccupyGridSpan);
                    this.GridTemplateContainerOnlyNumber.Children.Add(templateOnlyNum);
                    // 真正填充耗材的盘位（后期根据耗材占用盘位数动态改变Span值）
                    var template = new UserControls.ControlTemplate(templateIndex);
                    Grid.SetRow(template, 0);
                    Grid.SetRowSpan(template, ConstantsUtils.TemplateOccupyGridSpan);
                    Grid.SetColumn(template, 0);
                    Grid.SetColumnSpan(template, ConstantsUtils.TemplateOccupyGridSpan);
                    this.GridTemplateContainer.Children.Add(template);

                    templateCanUse.Add(template.Template);
                }
            }

            // 根目录读取Excel表格
            Task.Delay(1000).ContinueWith(t =>
            {
                Dispatcher.Invoke(ReadExcelFromRootPath);
            });

            // 初始化标题
            InitWindowTitle();

            // 如果有开门 或者 紧急停止，就拦截指令
            if (ParamsHelper.IO.DoorAvailable || ParamsHelper.IO.EmergencyStopAvailable)
            {
                // 设置指令被拦截回调
                CmdHelper.frmDAE.SetInterceptedCallBack(new CmdInterceptedCallBack());
            }

            // 初始化IO设备按钮
            InitIOWidget();

            // 更新运行进度条
            this.ControlProgressBar.SetProgressBar(ERunStatus.Initializing);
        }

        /// <summary>
        /// 初始化IO设备按钮
        /// </summary>
        private void InitIOWidget()
        {
            // 推出盘位
            if (ParamsHelper.HeadList[0].YMoveWithHead)
                this.BtnLaunchPlate.Visibility = Visibility.Collapsed;

            // 紫外灯
            if (!ParamsHelper.IO.UVAvailable)
                this.BtnUV.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// 指令被拦截回调
        /// </summary>
        public class CmdInterceptedCallBack : MyCallBack
        {
            public override void Callback()
            {
                if (mMainWindow.isRunning)
                {
                    mIsEmergencyStopIntercept = true;

                    // 马上停止下一个指令执行
                    CmdHelper.isManualPause = true;
                    CmdHelper.isManualStop = false;

                    mMainWindow.Dispatcher.Invoke(() =>
                    {
                        // 模拟手动点击“暂停”
                        mMainWindow.SetLoadingStatus(ERunStatus.Pause, true);
                        mMainWindow.CheckEmergencyStopAndShowMessageBox();
                    });
                }
            }
        }

        /// <summary>
        /// 检查急停状态并弹出框提示
        /// </summary>
        private void CheckEmergencyStopAndShowMessageBox()
        {
            // 弹窗存在禁止点击“继续”等按钮
            DockPanelAllBtnAvailable(false);
            var promptStr = (string)Application.Current.FindResource("Prompt_EmergencyStop_Is_Opened_Please_Init_First");
            if (MessageBox.Show(promptStr, (string)Application.Current.FindResource("Prompt"), MessageBoxButton.OK, MessageBoxImage.Warning) ==
                MessageBoxResult.OK)
            {
                // 查询仓门和急停状态
                BackgroundProcess.RunAsync(() => CmdHelper.DoorAndEmergencyStopQuery(false), delegate (object returnResult)
                {
                    Thread.Sleep(100);
                    var resultDoor = ParamsHelper.IO.DoorAvailable ? CmdHelper.frmDAE.IsDoorClosed : true;
                    var resultEmergencyStop = ParamsHelper.IO.EmergencyStopAvailable ? CmdHelper.frmDAE.IsEmergencyStopClosed : true;
                    if (resultDoor && resultEmergencyStop)
                    {
                        mMainWindow.Dispatcher.Invoke(() =>
                        {
                            mIsEmergencyStopClosedAgain = true;
                            mIsEmergencyStopIntercept = false;
                            // 恢复“继续”等按钮可点击
                            DockPanelAllBtnAvailable(true);
                        });
                    }
                    else
                    {
                        mMainWindow.Dispatcher.Invoke(() =>
                        {
                            mIsEmergencyStopClosedAgain = false;
                            CheckEmergencyStopAndShowMessageBox();
                        });
                    }
                });
            }
        }

        private void ControlEvent()
        {
            // 键盘事件
            this.KeyDown += OnKeyDown;

            // 菜单栏
            this.MenuItemUserSettingHead.Click += MenuItemOnClick;
            this.MenuItemModifyPwd.Click += MenuItemOnClick;
            this.MenuItemAbout.Click += MenuItemOnClick;

            // 紫外灯
            this.BtnUV.Click += BtnOnClick;

            // 运行
            this.BtnRun.Click += BtnOnClick;

            // 复位
            this.BtnReset.Click += BtnOnClick;

            // 推出盘位
            this.BtnLaunchPlate.Click += BtnOnClick;

            // 运行弹出框
            this.BtnPause.Click += BtnOnClick;
            this.BtnStop.Click += BtnOnClick;
            this.BtnContinue.Click += BtnOnClick;

            // 导入
            this.BtnImportData.Click += BtnOnClick;

            // 运行进度框可拖拽
            this.LayoutRunningLoading.MouseDown += (sender, args) =>
            {
                loadingStartPoint = args.GetPosition(this.mainWindow);
                loadingStartOffset = new Vector(LayoutLoadingRenderTransform.X, LayoutLoadingRenderTransform.Y);
                this.LayoutRunningLoading.CaptureMouse();
            };
            this.LayoutRunningLoading.MouseMove += (sender, args) =>
            {
                if (this.LayoutRunningLoading.IsMouseCaptured)
                {
                    Vector offset = Point.Subtract(args.GetPosition(this.mainWindow), loadingStartPoint);

                    LayoutLoadingRenderTransform.X = loadingStartOffset.X + offset.X;
                    LayoutLoadingRenderTransform.Y = loadingStartOffset.Y + offset.Y;
                }
            };
            this.LayoutRunningLoading.MouseUp += (sender, args) => { this.LayoutRunningLoading.ReleaseMouseCapture(); };
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space) // 空格，暂停 or 继续
            {
                if (isRunning)
                {
                    if (CmdHelper.isManualPause && !CmdHelper.isManualStop) // 暂停中按空格键
                    {
                        // 继续
                        this.BtnContinue.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                    else if (!CmdHelper.isManualPause && !CmdHelper.isManualStop) // 运行中按空格键
                    {
                        // 暂停
                        this.BtnPause.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                }
            }
        }

        private void MenuItemOnClick(object sender, RoutedEventArgs e)
        {
            if (ParamsHelper.Permission.Available && (sender.Equals(this.MenuItemUserSettingHead)))
            {
                WindowLogin wl = new WindowLogin();
                wl.ShowDialog();
                if (!wl.isSuccessful)
                    return;
            }

            if (sender.Equals(this.MenuItemUserSettingHead))
            {
                WindowCommonSettingHead wcsh1 = new WindowCommonSettingHead(0);
                wcsh1.ShowDialog();
            }
            else if (sender.Equals(this.MenuItemModifyPwd))
            {
                WindowPwdModify wpm = new WindowPwdModify();
                wpm.ShowDialog();
            }
            else if (sender.Equals(this.MenuItemAbout))
            {
                WindowAbout wa = new WindowAbout();
                wa.ShowDialog();
            }
        }

        private void BtnOnClick(object sender, RoutedEventArgs e)
        {
            // 运行
            if (sender.Equals(this.BtnRun))
            {
                // 网络未连接
                // if (!CmdHelper.frmDAE.isCanNetSuccess)
                // {
                //     MessageBox.Show((string)this.FindResource("Prompt_Host_Disconnect_Pls_Check_Again"));
                //     return;
                // }

                // 查询仓门状态
                if (ParamsHelper.IO.DoorAvailable)
                {
                    CmdHelper.DoorQuery(false);
                    Thread.Sleep(100);
                    // 仓门打开中
                    if (!CmdHelper.frmDAE.IsDoorClosed)
                    {
                        MessageBox.Show((string)this.FindResource("Prompt_Door_Is_Opened_Please_Close_And_Run"));
                        return;
                    }
                }
                // 急停按钮状态
                if (ParamsHelper.IO.EmergencyStopAvailable)
                {
                    CmdHelper.EmergencyStopQuery(false);
                    Thread.Sleep(100);
                    // 急停按钮打开中
                    if (!CmdHelper.frmDAE.IsEmergencyStopClosed)
                    {
                        MessageBox.Show((string)this.FindResource("Prompt_EmergencyStop_Is_Opened_Please_Close_And_Run"));
                        return;
                    }
                }

                // 提示没有导入文档
                if (seqList.Count == 0)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Pls_Import_File_First"));
                }
                else
                {
                    /**
                     * 计算额外多吸体积量是否超过了量程
                     */
                    var head1RangeOver = false;
                    var head2RangeOver = false;
                    for (var headIndex = 0; headIndex < ParamsHelper.HeadList.Count; headIndex++)
                    {
                        if (ParamsHelper.HeadList[headIndex].Available)
                        {
                            var absorbAllPercent = ParamsHelper.CommonSettingList[headIndex].AbsorbAirBeforePercent +
                                                   ParamsHelper.CommonSettingList[headIndex].AbsorbAirAfterPercent +
                                                   ParamsHelper.CommonSettingList[headIndex].AbsorbLiquidMorePercent;
                            var headLiquidRangeMax = ConstantsUtils.LiquidRangeMaxDic[ParamsHelper.HeadList[headIndex].HeadLiquidRange];
                            var headLiquidRangeReal = Convert.ToDecimal((int)ParamsHelper.HeadList[headIndex].HeadLiquidRange);
                            // 额外多吸体积
                            var additionalVolume = absorbAllPercent * 0.01m * headLiquidRangeReal;
                            // 移液头
                            if (additionalVolume >= headLiquidRangeMax)
                            {
                                if (headIndex == 0)
                                    head1RangeOver = true;
                                else if (headIndex == 1)
                                    head2RangeOver = true;
                            }
                        }
                    }
                    if (head1RangeOver || head2RangeOver)
                    {
                        var headStr = head1RangeOver ? (string)this.FindResource("Head1") : (string)this.FindResource("Head2");
                        MessageBox.Show(headStr + " " + (string)this.FindResource("Prompt_Air_Volume_Is_Greater_Than_Liquid_Range"));
                        return;
                    }

                    // 超过量程分液中途是否更换枪头
                    var replaceTipOverRange = (bool)this.CheckBoxReplaceTipOverRange.IsChecked;

                    /**
                     * 是否有足够枪头执行本轮
                    */
                    for (var headIndex = 0; headIndex < ParamsHelper.HeadList.Count; headIndex++)
                    {
                        if (!ParamsHelper.HeadList[headIndex].Available)
                            continue;

                        // 枪头剩余数量
                        var tipTotalCountRemain = 0;
                        // 枪头盘位
                        var tipTemplates = tipTemplateDict.Values.Where(p => p.HeadUsedIndex == headIndex);
                        foreach (var template in tipTemplates)
                        {
                            tipTotalCountRemain += TipHelper.CalculateTipRemainCountByHead(template);
                        }
                        // 所需枪头数目 = 每条移液信息是否取枪头 + 单条移液信息中超过量程分液是否换枪头
                        var tipTotalCountNeed = 0;
                        var thisRoundSeqList = seqList.Where(s => s.Round == 1).ToList();
                        TipHelper.CalculateTipNeedCountByHead(thisRoundSeqList, headIndex, null, ref tipTotalCountNeed, replaceTipOverRange);
                        // 是否中途需要置满枪头盒
                        //if (tipTotalCountNeed > tipTotalCountRemain)
                        //{
                        //    MessageBox.Show((string)this.FindResource("Prompt_Tip_Not_Enough_Pls_Fill_And_Start"));
                        //    return;
                        //}
                    }

                    // 运行
                    RunProcedure(replaceTipOverRange);
                }
            }
            // 复位
            else if (sender.Equals(this.BtnReset))
            {
                // 网络未连接
                if (!CmdHelper.frmDAE.isCanNetSuccess)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Host_Disconnect_Pls_Check_Again"));
                    return;
                }

                SetLoadingStatus(ERunStatus.Initializing);
                BackgroundProcess.RunAsync(() => CmdHelper.InitMachine(false, false), delegate (object returnResult)
                {
                    SetLoadingStatus(ERunStatus.Stop);
                });
            }
            // 推出盘位
            else if (sender.Equals(this.BtnLaunchPlate))
            {
                // 网络未连接
                if (!CmdHelper.frmDAE.isCanNetSuccess)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Host_Disconnect_Pls_Check_Again"));
                    return;
                }

                SetLoadingStatus(ERunStatus.Initializing);
                BackgroundProcess.RunAsync(() => CmdHelper.InitMachineAndEasy2Put(false, false), delegate (object returnResult)
                {
                    SetLoadingStatus(ERunStatus.Stop);
                });
            }
            // 导入
            else if (sender.Equals(this.BtnImportData))
            {
                ShowImportDialog();
            }
            // 暂停
            else if (sender.Equals(this.BtnPause))
            {
                SetLoadingStatus(ERunStatus.Pause);
            }
            // 停止
            else if (sender.Equals(this.BtnStop))
            {
                this.StopCaptureForRun();
                SetLoadingStatus(ERunStatus.Stop);
                // 检查移液头状态
                CheckHeadStatus();
            }
            // 继续
            else if (sender.Equals(this.BtnContinue))
            {
                SetLoadingStatus(ERunStatus.Continue);
            }
            // 紫外灯
            else if (sender.Equals(this.BtnUV))
            {
                // CmdHelper.UVOpen(false);
                // if (ParamsHelper.IO.LightAvailable)
                //     CmdHelper.LightClose(false);

                // 先决条件：如果存在门检测，就先判断门是否已关闭
                if (ParamsHelper.IO.DoorAvailable)
                {
                    CmdHelper.DoorQuery(false);
                    Thread.Sleep(100);
                    // 仓门打开中
                    if (!CmdHelper.frmDAE.IsDoorClosed)
                    {
                        MessageBox.Show((string)this.FindResource("Prompt_Door_Is_Opened_Please_Close_And_Try_Open_UV_Again"));
                        return;
                    }
                }
                WindowUV wuv = new WindowUV();
                wuv.ShowDialog();
            }
        }

        /// <summary>
        /// 检查移液头状态
        /// </summary>
        private void CheckHeadStatus()
        {
            var head1Status = CmdHelper.headStatusList[0];
            var head2Status = CmdHelper.headStatusList[1];
            // 如果枪头有液体，提示是否把液体喷回源孔
            if (head1Status.Head == EHeadStatus.Absorbed || head2Status.Head == EHeadStatus.Absorbed || head1Status.VolumeAbsorbMoreLeft > 0 || head2Status.VolumeAbsorbMoreLeft > 0)
            {
                // 哪个移液头
                var headUsedIndex = head1Status.Head == EHeadStatus.Absorbed || head1Status.VolumeAbsorbMoreLeft > 0 ? 0 : 1;
                var seq = seqList[CmdHelper.headStatusList[headUsedIndex].SeqIndex];
                if (ParamsHelper.IO.SerialPortAvailable || MessageBox.Show((string)this.FindResource("Prompt_If_Jet_Liquid_2_Source_Hole"),
                        (string)this.FindResource("Prompt"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    var headStatus = CmdHelper.headStatusList[headUsedIndex];
                    if (headStatus.Head == EHeadStatus.Absorbed || headStatus.VolumeAbsorbMoreLeft > 0)
                    {
                        BackgroundProcess.RunAsync(() => CmdHelper.ReJet2Source(headUsedIndex, seq, headStatus.SourceConsumableType, headStatus.SourceTemplateIndex, headStatus.SourceHoleIndex, false), delegate (object returnResult)
                        {
                            // 是否退枪头
                            PromptReleaseTip(headUsedIndex, false);
                        });
                    }
                }
                else
                {
                    // 是否退枪头
                    PromptReleaseTip(headUsedIndex, false);
                }
            }
            // 如果取枪头了，提示是否到退枪头位退枪头
            else if (head1Status.Head == EHeadStatus.TipTook || head2Status.Head == EHeadStatus.TipTook)
            {
                // 哪个移液头
                var headUsedIndex = head1Status.Head == EHeadStatus.TipTook ? 0 : 1;
                PromptReleaseTip(headUsedIndex, false);
            }
            // 如果喷液了，提示是否到退枪头位退枪头
            else if (head1Status.Head == EHeadStatus.Jetted || head2Status.Head == EHeadStatus.Jetted)
            {
                // 哪个移液头
                var headUsedIndex = head1Status.Head == EHeadStatus.Jetted ? 0 : 1;
                PromptReleaseTip(headUsedIndex, false);
            }
        }

        /// <summary>
        /// 提示是否退枪头
        /// </summary>
        /// <param name="headUsedIndex"></param>
        /// <param name="isNeedZ0AfterRelease">退枪头后是否需要高度复位</param>
        private void PromptReleaseTip(int headUsedIndex, bool isNeedZ0AfterRelease)
        {
            // 是否退枪头
            if (ParamsHelper.IO.SerialPortAvailable || MessageBox.Show((string)this.FindResource("Prompt_If_Release_Tip"),
                    (string)this.FindResource("Prompt"), MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                new Thread(() =>
                {
                    try
                    {
                        ActionReleaseTip(headUsedIndex, isNeedZ0AfterRelease, true, 0, false);
                    }
                    catch (ManualStopException e)
                    {
                    }
                }).Start();
            }
        }

        /// <summary>
        /// 构建轮次提示文本
        /// </summary>
        private string BuildRoundPrompt(int round, int maxRound)
        {
            var roundSeqs = seqList.Where(s => s.Round == round).ToList();

            // 收集本轮所有（盘位index, 盘名）对，按盘位index升序（从左往右、从上到下）去重排列
            var indexNamePairs = new List<(int index, string name)>();
            foreach (var seq in roundSeqs)
            {
                // 源盘：一条Seq可能跨多个源盘吸液（每个源盘都要摆放，必须全部列出）
                if (seq.SourceGroupList != null && seq.SourceGroupList.Count > 0)
                {
                    foreach (var sg in seq.SourceGroupList)
                        indexNamePairs.Add((sg.TemplateIndex, sg.TemplateName));
                }
                else
                {
                    indexNamePairs.Add((seq.SourceTemplateIndex, seq.SourceTemplateName));
                }
                // 靶盘：一条Seq可能跨多个靶盘喷液（每个靶盘都要摆放，必须全部列出，且各用各的盘名）
                for (var i = 0; i < seq.TargetTemplateIndexList.Count; i++)
                {
                    var targetName = seq.TargetTemplateNameList != null && seq.TargetTemplateNameList.Count > i
                        ? seq.TargetTemplateNameList[i]
                        : seq.TargetTemplateName;
                    indexNamePairs.Add((seq.TargetTemplateIndexList[i], targetName));
                }
            }

            var allNames = indexNamePairs
                .GroupBy(p => p.index)
                .OrderBy(g => g.Key)
                .Select(g => g.First().name)
                .Distinct()
                .ToList();

            return $"第 {round} / {maxRound} 轮，请摆放以下耗材后点击“确认”继续：\n" +
                   string.Join("\n", allNames.Select(n => "  • " + n));
        }

        /// <summary>
        /// 执行程序（带轮次提示）
        /// </summary>
        private void RunProcedure(bool replaceTipOverRange)
        {
            this.StartCaptureForRun();
            int maxRound = seqList.Count == 0 ? 1 : seqList.Max(s => s.Round);
            RunRound(replaceTipOverRange, maxRound);
        }

        /// <summary>
        /// 执行程序
        /// </summary>
        /// <param name="replaceTipOverRange">超过量程分液是否更换枪头</param>
        /// <param name="maxRound">最大轮次</param>
        /// <summary>
        /// 执行指定轮次（在后台线程中按轮次顺序运行，每轮结束后弹框提示）
        /// </summary>
        private void RunRound(bool replaceTipOverRange, int maxRound)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    for (int currentRound = 1; currentRound <= maxRound; currentRound++)
                    {
                        // 每轮开始前提示用户摆放耗材，用户取消则终止所有轮次
                        bool confirmed = false;
                        Dispatcher.Invoke(() =>
                        {
                            InitTemplates(currentRound);
                            if (ParamsHelper.IO.ScanAvailable)
                            {
                                var verifyWnd = new WindowBarcodeVerify(seqList, currentRound, maxRound, autoScan: false)
                                {
                                    Owner = this
                                };
                                verifyWnd.ShowDialog();
                                confirmed = verifyWnd.IsConfirmed;
                            }
                            else
                            {
                                confirmed = MessageBox.Show(
                                    BuildRoundPrompt(currentRound, maxRound),
                                    (string)this.FindResource("Prompt"),
                                    MessageBoxButton.OKCancel,
                                    MessageBoxImage.Warning) == MessageBoxResult.OK;
                            }
                        });
                        if (!confirmed)
                        {
                            this.StopCaptureForRun();
                            Dispatcher.Invoke(() => SetLoadingStatus(ERunStatus.Stop));
                            return;
                        }

                        Dispatcher.Invoke(() => SetLoadingStatus(ERunStatus.Running));

                        LogHelper.InfoTitle((string)this.FindResource("ExecFile") + "《" + excelFilesNameImported + "》 第" + currentRound + "轮");

                        CalcCalibration();

                        for (var headIndex = 0; headIndex < ParamsHelper.HeadList.Count; headIndex++)
                            if (ParamsHelper.HeadList[headIndex].Available)
                                CmdHelper.SpeedSet(headIndex, EAxis.All, "", 100, true);

                        CmdHelper.InitMachine(true, false);

                        TakeActionForRound(replaceTipOverRange, currentRound);

                        CmdHelper.InitMachineAndEasy2Put(true, false);

                        LogHelper.InfoTail((string)this.FindResource("ExecCompleted") + " 第" + currentRound + "轮");
                    }

                    // 全部轮次完成
                    this.StopCaptureForRun();
                    Dispatcher.Invoke(() =>
                    {
                        SetLoadingStatus(ERunStatus.Stop);
                        // 退枪头位置置满
                        for (var headIndex = 0; headIndex < ParamsHelper.CommonSettingList.Count; headIndex++)
                        {
                            var commonSetting = ParamsHelper.CommonSettingList[headIndex];
                            if (commonSetting.ReleaseTipBack2TakePos)
                            {
                                foreach (var tipTemplate in tipTemplateDict.Values.Where(p => p.HeadUsedIndex == headIndex))
                                    tipTemplate.SplitButtonTipsBoxPos.SelectedIndex = 0;
                            }
                        }
                        MessageBox.Show((string)this.FindResource("Prompt_Liquid_Relief_Success"));
                    });
                }
                catch (ManualStopException) { }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        /// <summary>
        /// 仅执行 Round == currentRound 的 Seq
        /// </summary>
        private void TakeActionForRound(bool replaceTipOverRange, int currentRound)
        {
            var thisRoundSeqList = seqList.Where(s => s.Round == currentRound).ToList();

            // 每个seq占全部thisRoundSeqList的百分比
            double percentEachSeq = 100.0 / thisRoundSeqList.Count;
            // 每完成一步增加的百分比（4个基本动作：取枪头、吸液、喷液、退枪头）
            double percentEachStep = percentEachSeq / 4;
            // 每个seq运行所需时间（默认30s，通过不断计算刷新本值）
            double timeNeedEachSeq = 30;
            // 本Seq开始时间
            var dateTimeStart = DateTime.Now;
            // 本Seq结束时间
            var dateTimeStop = DateTime.Now;
            // 重复次数计数器
            var repeatTick = 0;

            for (var i = 0; i < thisRoundSeqList.Count; i++)
            {
                // 当前移液信息
                var seq = thisRoundSeqList.ElementAt(i);
                // 下一个移液信息
                var seqNext = i == thisRoundSeqList.Count - 1 ? null : thisRoundSeqList.ElementAt(i + 1);

                // 多通道信息复位（默认单通道）
                CmdHelper.multiChannels = new List<int> { 1 };
                CmdHelper.multiChannelVolumes = null;

                // 确保WAIT特殊指令能暂停
                CmdHelper.ManualStop(false);

                // 判断是否为重复执行特殊指令
                if (seq.Cmd.ToLower().Contains(AutoLiquid_Library.Utils.ConstantsUtils.RepeatCmd.ToLower()))
                {
                    // 需要重复的次数（0代表无限次）
                    var repeatTimeStr = seq.Cmd.ToLower()
                        .Replace(AutoLiquid_Library.Utils.ConstantsUtils.RepeatCmd.ToLower(), "").Trim();
                    var repeatTime = repeatTimeStr.Equals("") ? 0 : Int32.Parse(repeatTimeStr);
                    if (repeatTime != 0 && repeatTick >= repeatTime)
                    {
                        this.ControlProgressBar.SetProgressBar(100.0);
                        continue;
                    }

                    i = -1;
                    // // 初始化盘位信息
                    // Dispatcher.Invoke(InitTemplates);
                    // // 分配退枪头信息
                    // AllocateReleaseTipInfo();
                    repeatTick++;
                }

                dateTimeStart = DateTime.Now;

                // 更新倒计时
                Dispatcher.Invoke(() =>
                {
                    // 第一个Seq默认给30s倒计时
                    var totalTimeNeed = timeNeedEachSeq * (thisRoundSeqList.Count - i);
                    this.ControlProgressBar.UpdateTimeRemain(totalTimeNeed);
                });

                // 是否不执行该序列
                if (seq.IsComment)
                    continue;

                // 是否只有特殊指令
                if (seq.IsCmdOnly)
                {
                    // 执行特殊指令
                    ParseCmdLine(seq.Cmd, seq.IsTxtLink);
                    continue;
                }

                // 使用枪头Index
                var headUsedIndex = seq.HeadUsedIndex;
                CmdHelper.headStatusList[headUsedIndex].SeqIndex = i;

                // 枪头盒
                var tipTemplateIndex = seq.TipTemplateIndex;
                var tipTemplateAssign = seq.TipTemplateAssign;
                var tipTemplateConsumableType = seq.TipTemplateConsumableType;
                var tipChannel = seq.TipChannel;

                // 源盘
                var sourceTemplateIndex = seq.SourceTemplateIndex;
                var sourceTemplateConsumableType = seq.SourceTemplateConsumableType;
                // 20250625 SourceHoleIndex改成SourceHoleIndexList
                // var sourceHoleIndex = seq.SourceHoleIndex;
                var sourceHoleIndexList = seq.SourceHoleIndexList;
                var sourceVolumeAbsorbMore = seq.SourceVolumeAbsorbMore;

                // 靶盘
                var targetTemplateIndexList = seq.TargetTemplateIndexList;
                var targetTemplateConsumableType = seq.TargetTemplateConsumableType;
                var targetHoleIndexList = seq.TargetHoleIndexList;
                var volumeEachList = seq.VolumeEachList.Select(p => p.Calibration).ToList();

                // 梯度稀释
                var serialDilute = seq.SerialDilute;

                /**
                 * 特殊指令
                 */
                var cmd = seq.Cmd;

                // 枪头盒偏移
                var tipBoxOffsetXStr = ObjectUtils.GetCmdAccordTag(cmd,
                    AutoLiquid_Library.Utils.ConstantsUtils.TipBoxOffsetXCmd, seq.IsTxtLink);
                var tipBoxOffsetYStr = ObjectUtils.GetCmdAccordTag(cmd,
                    AutoLiquid_Library.Utils.ConstantsUtils.TipBoxOffsetYCmd, seq.IsTxtLink);
                var tipBoxOffsetZStr = ObjectUtils.GetCmdAccordTag(cmd,
                    AutoLiquid_Library.Utils.ConstantsUtils.TipBoxOffsetZCmd, seq.IsTxtLink);
                CmdHelper.tipBoxOffset.X = tipBoxOffsetXStr.Equals("") ? 0m : decimal.Parse(tipBoxOffsetXStr);
                CmdHelper.tipBoxOffset.Y = tipBoxOffsetYStr.Equals("") ? 0m : decimal.Parse(tipBoxOffsetYStr);
                CmdHelper.tipBoxOffset.Z = tipBoxOffsetZStr.Equals("") ? 0m : decimal.Parse(tipBoxOffsetZStr);

                // 退枪头盘位Index 
                var releaseTipTemplateIndexStr = ObjectUtils.GetCmdAccordTag(cmd,
                     AutoLiquid_Library.Utils.ConstantsUtils.ReleaseTipTemplateCmd, seq.IsTxtLink);
                CmdHelper.releaseTipTemplateIndex = releaseTipTemplateIndexStr.Equals("") ? (int?)null : int.Parse(releaseTipTemplateIndexStr) - 1;

                // 多吸液体返回源孔喷出
                var reJet2Source = seq.ReJet2Source;

                // 移液头最大量程
                var headLiquidRangeMax = ConstantsUtils.LiquidRangeMaxDic[ParamsHelper.HeadList[headUsedIndex].HeadLiquidRange];
                // 移液头实际量程
                var headLiquidRangeReal = Convert.ToDecimal((int)ParamsHelper.HeadList[headUsedIndex].HeadLiquidRange);

                // 靶孔数目（区分一吸一喷还是一吸多喷）
                var targetHoleIndexCount = targetHoleIndexList.Count;
                // 是否多通道移液（n吸n喷）
                var isMultiChannel = sourceHoleIndexList.Count > 1 && targetHoleIndexCount > 1;
                // 是否一吸多喷
                var isOne2More = targetHoleIndexCount > 1 && !isMultiChannel;

                /**
                 * 当前机器移液量程（x微升的机器会存在吸喷多于x微升 或者 一吸多喷多次吸液的情况，所以要采取多次吸液）
                 */
                // 分液次数
                var liquidAbsorbCount = 1;
                // 每次吸液量
                var liquidVolumeAbsorbEach = 0m;
                // 一吸多喷中，超过量程吸喷液信息
                var One2MoreInfoList = new List<One2More>();
                // 额外多吸体积
                var additionalVolume = serialDilute ? 0 : (ParamsHelper.CommonSettingList[headUsedIndex].AbsorbAirBeforePercent + ParamsHelper.CommonSettingList[headUsedIndex].AbsorbAirAfterPercent) * 0.01m * headLiquidRangeReal;

                /**
                 * 计算吸液次数和每次吸液体积
                 */
                // 一吸一喷
                if (!isOne2More)
                {
                    // 多通道（n吸n喷）：每个通道独立吸液，按最大单通道体积做量程判断
                    if (isMultiChannel)
                    {
                        liquidVolumeAbsorbEach = volumeEachList.Max();
                    }
                    else
                    {
                        // 一共吸取的体积
                        var liquidVolumeTotal = 0m;
                        for (var j = 0; j < targetHoleIndexCount; j++)
                        {
                            // 如果一吸多喷投入体积只有一个，就默认为相同体积，否则体积数必须等于靶孔数
                            if (volumeEachList.Count > 1)
                                liquidVolumeAbsorbEach += volumeEachList[j];
                            else
                                liquidVolumeAbsorbEach += volumeEachList[0];
                        }
                        liquidVolumeTotal = liquidVolumeAbsorbEach;

                        // 注意：需要加上空气量再比较，（吸液前后空气量 + 吸液量）是否大于量程的最大值
                        while (liquidVolumeAbsorbEach + additionalVolume > headLiquidRangeMax)
                        {
                            liquidAbsorbCount++;
                            liquidVolumeAbsorbEach = liquidVolumeTotal / liquidAbsorbCount;
                        }
                    }
                }
                // 一吸多喷
                else
                {
                    // 上次移液截取的孔位开始index
                    var lastStartIndex = 0;
                    // lastStartIndex已经开始计数中
                    var lastStartIndexCalculating = false;

                    // 多吸体积
                    if (!serialDilute)
                    {
                        if (sourceVolumeAbsorbMore > 0)
                            additionalVolume += sourceVolumeAbsorbMore;
                        else
                        {
                            // 如果之前的seq已经多吸，则additionalVolume加上枪头液体剩余量
                            if (CmdHelper.headStatusList[headUsedIndex].VolumeAbsorbMoreLeft > 0)
                                additionalVolume += CmdHelper.headStatusList[headUsedIndex].VolumeAbsorbMoreLeft;
                            else
                                additionalVolume += ParamsHelper.CommonSettingList[headUsedIndex].AbsorbLiquidMorePercent * 0.01m * headLiquidRangeReal;
                        }
                    }

                    for (var index = 0; index < seq.TargetHoleIndexList.Count; index++)
                    {
                        // 当前孔吸液体积
                        var volumeCurrentHole = volumeEachList.Count == 1
                            ? volumeEachList[0]
                            : volumeEachList[index];
                        // 下一孔吸液体积
                        var volumeNextHole = 0m;
                        if (index + 1 < seq.TargetHoleIndexList.Count)
                        {
                            volumeNextHole = volumeEachList.Count == 1
                                ? volumeEachList[0]
                                : volumeEachList[index + 1];
                        }

                        // 当前孔吸液体积 > 量程
                        if (volumeCurrentHole + additionalVolume > headLiquidRangeMax)
                        {
                            var absorbCountInThisHoleOne2More = 1; // 本孔分液次数
                            liquidVolumeAbsorbEach = volumeCurrentHole;
                            while (liquidVolumeAbsorbEach + additionalVolume > headLiquidRangeMax)
                            {
                                absorbCountInThisHoleOne2More++;
                                liquidVolumeAbsorbEach = volumeCurrentHole / absorbCountInThisHoleOne2More;
                            }

                            for (var absortIndex = 0; absortIndex < absorbCountInThisHoleOne2More; absortIndex++)
                            {
                                var one2More = new One2More
                                {
                                    SourceVolumeAbsorbEach = liquidVolumeAbsorbEach,
                                    TargetTemplateIndexListEach = seq.TargetTemplateIndexList.Count == 1
                                    ? seq.TargetTemplateIndexList
                                    : seq.TargetTemplateIndexList.GetRange(index, 1),
                                    TargetHoleIndexListEach = seq.TargetHoleIndexList.GetRange(index, 1),
                                    TargetVolumeJetListEach = new List<decimal> { liquidVolumeAbsorbEach }
                                };
                                One2MoreInfoList.Add(one2More);

                                liquidAbsorbCount++;
                            }
                            liquidVolumeAbsorbEach = 0;
                            lastStartIndex = index;
                            lastStartIndexCalculating = false;
                        }
                        else
                        {
                            liquidVolumeAbsorbEach += volumeCurrentHole;
                            if (serialDilute) liquidVolumeAbsorbEach = volumeCurrentHole;

                            // 如果叠加体积超过量程，剔除现在的孔
                            if (liquidVolumeAbsorbEach + additionalVolume > headLiquidRangeMax && !serialDilute)
                            {
                                // 前n-1次分液（n为分液次数）
                                var indexCount = index - lastStartIndex;
                                var one2More = new One2More
                                {
                                    SourceVolumeAbsorbEach = liquidVolumeAbsorbEach - volumeCurrentHole, // 减去当前孔多余的体积
                                    TargetTemplateIndexListEach = seq.TargetTemplateIndexList.Count == 1
                                        ? seq.TargetTemplateIndexList
                                        : seq.TargetTemplateIndexList.GetRange(lastStartIndex, indexCount),
                                    TargetHoleIndexListEach =
                                        seq.TargetHoleIndexList.GetRange(lastStartIndex, indexCount),
                                    TargetVolumeJetListEach = volumeEachList.Count == 1
                                        ? volumeEachList
                                        : volumeEachList.GetRange(lastStartIndex, indexCount)
                                };
                                One2MoreInfoList.Add(one2More);

                                liquidAbsorbCount++;
                                liquidVolumeAbsorbEach = 0;
                                lastStartIndex = index;
                                lastStartIndexCalculating = false;
                                index -= 1; // 从上一个靶孔开始检索
                            }
                            else
                            {
                                if (!lastStartIndexCalculating)
                                {
                                    lastStartIndex = index;
                                    lastStartIndexCalculating = true;
                                }

                                // 如果下一孔超过量程，处理之前的孔
                                if (volumeNextHole + additionalVolume > headLiquidRangeMax && !serialDilute)
                                {
                                    var indexCount = index - lastStartIndex + 1;
                                    var one2More = new One2More
                                    {
                                        SourceVolumeAbsorbEach = liquidVolumeAbsorbEach,
                                        TargetTemplateIndexListEach = seq.TargetTemplateIndexList.Count == 1
                                            ? seq.TargetTemplateIndexList
                                            : seq.TargetTemplateIndexList.GetRange(lastStartIndex, indexCount),
                                        TargetHoleIndexListEach =
                                            seq.TargetHoleIndexList.GetRange(lastStartIndex, indexCount),
                                        TargetVolumeJetListEach = volumeEachList.Count == 1
                                            ? volumeEachList
                                            : volumeEachList.GetRange(lastStartIndex, indexCount)
                                    };
                                    One2MoreInfoList.Add(one2More);

                                    liquidAbsorbCount++;
                                    liquidVolumeAbsorbEach = 0;
                                    lastStartIndex = index;
                                    lastStartIndexCalculating = false;
                                }
                            }

                        }
                    }

                    //最后一次分液
                    if (liquidVolumeAbsorbEach != 0)
                    {
                        var lastRoundOne2More = new One2More();
                        var lastRoundIndexCount = targetHoleIndexCount - lastStartIndex;
                        lastRoundOne2More.SourceVolumeAbsorbEach = liquidVolumeAbsorbEach;
                        lastRoundOne2More.TargetTemplateIndexListEach = seq.TargetTemplateIndexList.Count == 1
                            ? seq.TargetTemplateIndexList
                            : seq.TargetTemplateIndexList.GetRange(lastStartIndex, lastRoundIndexCount);
                        lastRoundOne2More.TargetHoleIndexListEach = seq.TargetHoleIndexList.GetRange(lastStartIndex, lastRoundIndexCount);
                        lastRoundOne2More.TargetVolumeJetListEach = volumeEachList.Count == 1
                            ? volumeEachList
                            : volumeEachList.GetRange(lastStartIndex, lastRoundIndexCount);
                        One2MoreInfoList.Add(lastRoundOne2More);
                    }

                    // 再次处理一下吸液次数，预防超出Index范围
                    liquidAbsorbCount = One2MoreInfoList.Count;
                }

                /**
                 * 流程动作逻辑：
                 * 分两种情况：1吸n喷 或者 n吸1喷；n为1次~多次
                 *
                 * 情况1：1吸n喷
                 * ①如果体积只有1个且为0，且靶盘位置不为空，直接到靶盘执行喷液动作
                 * ②其余按照正常逻辑进行
                 *
                 * 情况2：n吸1喷
                 */
                // 1吸n喷
                if (sourceHoleIndexList.Count == 1)
                {
                    var sourceHoleIndex = seq.SourceHoleIndexList[0];
                    // 直接到靶盘执行喷液动作
                    if (volumeEachList.Count == 1 && volumeEachList[0] == 0 && targetTemplateIndexList.Count == 1 && targetHoleIndexList.Count == 1)
                    {
                        // 到靶盘位置喷液
                        CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateConsumableType,
                            seqNext?.SourceTemplateConsumableType, false,
                            targetTemplateIndexList[0], targetHoleIndexList[0], seq, liquidVolumeAbsorbEach, reJet2Source);
                    }
                    else
                    {
                        // 取枪头，第一个序列必须取枪头
                        if (seq.IsTakeTip)
                            ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);
                        // 更新进度条
                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                        // 一次吸液
                        if (liquidAbsorbCount == 1)
                        {
                            // 吸液
                            CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateIndexList[0], seq, liquidVolumeAbsorbEach, isOne2More);
                            // 更新进度条
                            this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                            // 一吸一喷
                            if (!isOne2More)
                            {
                                CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateConsumableType,
                                    seqNext?.SourceTemplateConsumableType, seq.IsReleaseTip,
                                    targetTemplateIndexList[0], targetHoleIndexList[0], seq, liquidVolumeAbsorbEach, reJet2Source);
                            }
                            // 一吸多喷
                            else
                                CmdHelper.JetMultiLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateConsumableType, seqNext?.SourceTemplateConsumableType, seq.IsReleaseTip, targetTemplateIndexList, targetHoleIndexList, seq, volumeEachList, reJet2Source);
                            // 更新进度条
                            this.ControlProgressBar.IncreaseProgressBar(percentEachStep);
                        }
                        // 多次吸液
                        else
                        {
                            // 分液次数最后Index
                            var lastLiquidAbsorbCountIndex = liquidAbsorbCount - 1;

                            // 一吸一喷
                            if (!isOne2More)
                            {
                                for (var j = 0; j < liquidAbsorbCount; j++)
                                {
                                    // 分液超过量程是否更换枪头（本次移液序列第2个分液之后判断）
                                    if (replaceTipOverRange && j > 0)
                                        ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);

                                    // 吸液
                                    CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateIndexList[0], seq,
                                        liquidVolumeAbsorbEach, false);
                                    // 更新进度条
                                    if (j == lastLiquidAbsorbCountIndex)
                                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                                    // 喷液
                                    // 判断喷完液后是否退枪头
                                    var releaseTip = j < lastLiquidAbsorbCountIndex ? replaceTipOverRange : seq.IsReleaseTip;
                                    CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateConsumableType, sourceTemplateConsumableType, releaseTip, targetTemplateIndexList[0],
                                        targetHoleIndexList[0], seq, liquidVolumeAbsorbEach, reJet2Source && lastLiquidAbsorbCountIndex == j);
                                    // 更新进度条
                                    if (j == lastLiquidAbsorbCountIndex)
                                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                                    // 退枪头（本次移液序列倒数第2个分液之前判断）
                                    if (replaceTipOverRange && j < lastLiquidAbsorbCountIndex)
                                        ActionReleaseTip(headUsedIndex, false, false, seq.ReleaseTipPosIndex, true);
                                }
                            }
                            // 一吸多喷
                            else
                            {
                                for (var j = 0; j < liquidAbsorbCount; j++)
                                {
                                    var one2MoreInfo = One2MoreInfoList[j];

                                    // 分液超过量程是否更换枪头（本次移液序列第2个分液之后判断）
                                    if (replaceTipOverRange && j > 0)
                                        ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);

                                    // 吸液
                                    CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateIndexList[0], seq, one2MoreInfo.SourceVolumeAbsorbEach, true);
                                    // 更新进度条
                                    if (j == lastLiquidAbsorbCountIndex)
                                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                                    // 判断喷完液后是否退枪头
                                    var releaseTip = j < lastLiquidAbsorbCountIndex ? replaceTipOverRange : seq.IsReleaseTip;
                                    // 喷液
                                    CmdHelper.JetMultiLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateConsumableType, sourceTemplateConsumableType, releaseTip, one2MoreInfo.TargetTemplateIndexListEach,
                                        one2MoreInfo.TargetHoleIndexListEach, seq, one2MoreInfo.TargetVolumeJetListEach, reJet2Source && lastLiquidAbsorbCountIndex == j);
                                    // 更新进度条
                                    if (j == lastLiquidAbsorbCountIndex)
                                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                                    // 退枪头（本次移液序列倒数第2个分液之前判断）
                                    if (replaceTipOverRange && j < lastLiquidAbsorbCountIndex)
                                        ActionReleaseTip(headUsedIndex, false, false, seq.ReleaseTipPosIndex, true);
                                }
                            }
                        }
                    }
                }
                // n吸n喷（多通道移液）
                //else if (sourceHoleIndexList.Count > 1 && targetHoleIndexCount > 1)
                //{
                //    // 设置本次使用的通道（通道号 = 1..N）与各通道体积
                //    var allChannelList = Enumerable.Range(1, sourceHoleIndexList.Count).ToList();
                //    CmdHelper.multiChannels = allChannelList;
                //    CmdHelper.multiChannelVolumes = volumeEachList;
                //    // 取枪头，第一个序列必须取枪头
                //    if (seq.IsTakeTip)
                //        ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);

                //    // 吸液：按源盘分组逐个源盘吸液（单源盘时只有一组，行为与原来一致）
                //    if (seq.SourceGroupList.Count > 0)
                //    {
                //        foreach (var sg in seq.SourceGroupList)
                //        {
                //            // 本组各通道的体积
                //            var groupVolumeList = new List<decimal>();
                //            foreach (var ch in sg.ChannelList)
                //                groupVolumeList.Add(volumeEachList[ch - 1]);
                //            CmdHelper.multiChannels = sg.ChannelList;
                //            CmdHelper.multiChannelVolumes = groupVolumeList;
                //            // 多个源盘吸液时，每组通道需要各自的前导气封
                //            if (seq.SourceGroupList.Count > 1)
                //                CmdHelper.headStatusList[headUsedIndex].VolumeAirLeft = 0;
                //            // 吸液（源孔定位用本组基准孔 = 通道1对准的孔）
                //            CmdHelper.absorbMarkHoleList = sg.HoleIndexList;
                //            CmdHelper.AbsorbLiquid(headUsedIndex, sg.ConsumableType, targetTemplateConsumableType, sg.TemplateIndex, sg.ReferenceHoleIndex, targetTemplateIndexList[0], seq, liquidVolumeAbsorbEach, false);
                //        }
                //    }
                //    else
                //    {
                //        // 兼容非Excel导入的序列
                //        CmdHelper.multiChannels = allChannelList;
                //        CmdHelper.multiChannelVolumes = volumeEachList;
                //        CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndexList[0], targetTemplateIndexList[0], seq, liquidVolumeAbsorbEach, false);
                //    }
                //    // 更新进度条
                //    this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                //    // 喷液：按靶盘分组逐个靶盘喷液
                //    //   （单靶盘时只有一组 = 一次喷完所有通道；多靶盘时每盘只喷属于该盘的通道）
                //    var jetTargetGroupList = seq.TargetGroupList.Count > 0
                //        ? seq.TargetGroupList
                //        : new List<SeqTargetGroup>
                //        {
                //            new SeqTargetGroup
                //            {
                //                TemplateName = seq.TargetTemplateName,
                //                TemplateIndex = targetTemplateIndexList[0],
                //                ConsumableType = targetTemplateConsumableType,
                //                ChannelList = allChannelList,
                //                HoleIndexList = targetHoleIndexList,
                //                ReferenceHoleIndex = targetHoleIndexList[0]
                //            }
                //        };
                //    for (var gi = 0; gi < jetTargetGroupList.Count; gi++)
                //    {
                //        var tg = jetTargetGroupList[gi];
                //        // 本组各通道的体积
                //        var groupVolumeList = new List<decimal>();
                //        foreach (var ch in tg.ChannelList)
                //            groupVolumeList.Add(volumeEachList[ch - 1]);
                //        CmdHelper.multiChannels = tg.ChannelList;
                //        CmdHelper.multiChannelVolumes = groupVolumeList;
                //        // 标记本组实际使用的靶孔
                //        CmdHelper.jetMarkHoleList = tg.HoleIndexList;
                //        // 最后一组喷完才退枪头
                //        var releaseTip = gi == jetTargetGroupList.Count - 1 && seq.IsReleaseTip;
                //        // 喷液（靶孔定位用基准孔 = 通道1对准的孔，各靶盘通用）
                //        CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndexList[0], tg.ConsumableType,
                //            seqNext?.SourceTemplateConsumableType, releaseTip,
                //            tg.TemplateIndex, tg.ReferenceHoleIndex, seq, liquidVolumeAbsorbEach, reJet2Source);
                //    }
                //    // 喷液后恢复全部通道
                //    CmdHelper.multiChannels = allChannelList;
                //    CmdHelper.multiChannelVolumes = volumeEachList;
                //}
                // n吸n喷（多通道移液）
                else if (sourceHoleIndexList.Count > 1 && targetHoleIndexCount > 1)
                {
                    // 设置本次使用的通道（通道号 = 1..N）与各通道体积
                    var allChannelList = Enumerable.Range(1, sourceHoleIndexList.Count).ToList();
                    CmdHelper.multiChannels = allChannelList;
                    CmdHelper.multiChannelVolumes = volumeEachList;
                    // 取枪头，第一个序列必须取枪头
                    if (seq.IsTakeTip)
                        ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);

                    // 吸液：按吸液动作组逐组吸液（源孔分散在多盘/多列时 → 多次吸液）
                    if (seq.AbsorbActionList.Count > 0)
                    {
                        foreach (var ag in seq.AbsorbActionList)
                        {
                            // 本组各通道的体积
                            var groupVolumeList = new List<decimal>();
                            foreach (var ch in ag.ChannelList)
                                groupVolumeList.Add(volumeEachList[ch - 1]);
                            CmdHelper.multiChannels = ag.ChannelList;
                            CmdHelper.multiChannelVolumes = groupVolumeList;
                            // 多次吸液时，每组通道需要各自的前导气封
                            if (seq.AbsorbActionList.Count > 1)
                                CmdHelper.headStatusList[headUsedIndex].VolumeAirLeft = 0;
                            // 标记本组实际使用的源孔
                            CmdHelper.absorbMarkHoleList = ag.HoleIndexList;
                            // 吸液（源孔定位用本组基准孔 + Y偏移，保证各通道对准各自源孔）
                            CmdHelper.AbsorbLiquid(headUsedIndex, ag.ConsumableType, targetTemplateConsumableType, ag.TemplateIndex, ag.ReferenceHoleIndex, targetTemplateIndexList[0], seq, liquidVolumeAbsorbEach, false);
                        }
                    }
                    else
                    {
                        // 兼容非Excel导入的序列
                        CmdHelper.multiChannels = allChannelList;
                        CmdHelper.multiChannelVolumes = volumeEachList;
                        CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndexList[0], targetTemplateIndexList[0], seq, liquidVolumeAbsorbEach, false);
                    }
                    // 更新进度条
                    this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                    // 喷液：按喷液动作组逐组喷液（靶孔对齐 → 一次喷完；不对齐 → 逐通道喷）
                    var jetActionList = seq.JetActionList.Count > 0
                        ? seq.JetActionList
                        : new List<SeqActionGroup>
                        {
                            new SeqActionGroup
                            {
                                TemplateName = seq.TargetTemplateName,
                                TemplateIndex = targetTemplateIndexList[0],
                                ConsumableType = targetTemplateConsumableType,
                                ChannelList = allChannelList,
                                HoleIndexList = targetHoleIndexList,
                                ReferenceHoleIndex = targetHoleIndexList[0]
                            }
                        };
                    for (var gi = 0; gi < jetActionList.Count; gi++)
                    {
                        var jg = jetActionList[gi];
                        // 本组各通道的体积
                        var groupVolumeList = new List<decimal>();
                        foreach (var ch in jg.ChannelList)
                            groupVolumeList.Add(volumeEachList[ch - 1]);
                        CmdHelper.multiChannels = jg.ChannelList;
                        CmdHelper.multiChannelVolumes = groupVolumeList;
                        // 标记本组实际使用的靶孔
                        CmdHelper.jetMarkHoleList = jg.HoleIndexList;
                        // 最后一组喷完才退枪头
                        var releaseTip = gi == jetActionList.Count - 1 && seq.IsReleaseTip;
                        // 喷液（靶孔定位用基准孔 + Y偏移，保证各通道对准各自靶孔）
                        CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, sourceHoleIndexList[0], jg.ConsumableType,
                            seqNext?.SourceTemplateConsumableType, releaseTip,
                            jg.TemplateIndex, jg.ReferenceHoleIndex, seq, liquidVolumeAbsorbEach, reJet2Source);
                    }
                    // 喷液后恢复全部通道（退枪头时要把本次取的所有枪头都退掉）
                    CmdHelper.multiChannels = allChannelList;
                    CmdHelper.multiChannelVolumes = volumeEachList;
                }
                // n吸1喷
                else if (sourceHoleIndexList.Count > 1)
                {
                    // 取枪头，第一个序列必须取枪头
                    if (seq.IsTakeTip)
                        ActionTakeTip(headUsedIndex, tipTemplateAssign, tipTemplateIndex, tipTemplateConsumableType, sourceTemplateConsumableType, tipChannel);
                    // 更新进度条
                    this.ControlProgressBar.IncreaseProgressBar(percentEachStep);

                    // 吸液
                    foreach (var sourceHoleIndex in sourceHoleIndexList)
                    {
                        CmdHelper.AbsorbLiquid(headUsedIndex, sourceTemplateConsumableType, targetTemplateConsumableType, sourceTemplateIndex, sourceHoleIndex, targetTemplateIndexList[0], seq,
                            liquidVolumeAbsorbEach, false);
                        // 更新进度条
                        this.ControlProgressBar.IncreaseProgressBar(percentEachStep);
                    }
                    // 喷液
                    CmdHelper.JetSingleLiquid(headUsedIndex, sourceTemplateConsumableType, sourceTemplateIndex, null, targetTemplateConsumableType,
                        seqNext?.SourceTemplateConsumableType, seq.IsReleaseTip,
                        targetTemplateIndexList[0], targetHoleIndexList[0], seq, liquidVolumeAbsorbEach, false, true);
                    // 更新进度条
                    this.ControlProgressBar.IncreaseProgressBar(percentEachStep);
                }

                // 执行特殊指令
                ParseCmdLine(cmd, seq.IsTxtLink);

                /**
                 * 退枪头
                 */
                if (seq.IsReleaseTip && CmdHelper.headStatusList[headUsedIndex].Head != EHeadStatus.TipReleased)
                    ActionReleaseTip(headUsedIndex, seqNext != null && seqNext.HeadUsedIndex != headUsedIndex, false, seq.ReleaseTipPosIndex, true);

                // 更新进度条
                if (seqNext == null) // 最后的seq
                    this.ControlProgressBar.SetProgressBar(100.0);
                else
                    this.ControlProgressBar.SetProgressBar(percentEachSeq * (i + 1));

                // 计算本次Seq所用秒数
                dateTimeStop = DateTime.Now;
                timeNeedEachSeq = (dateTimeStop - dateTimeStart).TotalSeconds;
            }
        }

        /// <summary>
        /// 导入文档
        /// </summary>
        private void ShowImportDialog()
        {
            OpenFileDialog dialog = new OpenFileDialog();
            dialog.Filter = "Excel Files|*.xls;*.xlsx;*.xlsm";
            var result = dialog.ShowDialog();
            if (result == true)
            {
                // 导入excel
                excelFilesNameImported = dialog.SafeFileName;
                ImportExcel(dialog.FileName);
            }
        }

        /// <summary>
        /// 导入Excel
        /// </summary>
        /// <param name="filePath">文件路径</param>
        private void ImportExcel(string filePath)
        {
            // 解析excel数据
            this.LayoutImportLoading.Visibility = Visibility.Visible;
            BackgroundProcess.RunAsync(() => ParseDataFromExcel(filePath), delegate (object returnResult)
            {
                this.LayoutImportLoading.Visibility = Visibility.Collapsed;
                if ((bool)returnResult)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Import_Success"));
                }
                else
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Import_Error"));
                }
            });
        }

        /// <summary>
        /// 判断两个孔位是否垂直相邻（A1Pos=LeftTop 时：数字相同、字母相邻，如 A01 → B01）
        /// </summary>
        /// <param name="pos1">孔位字符串，如 A01</param>
        /// <param name="pos2">孔位字符串，如 B01</param>
        /// <returns></returns>
        private static bool IsVerticalAdjacentHole(string pos1, string pos2)
        {
            if (string.IsNullOrEmpty(pos1) || string.IsNullOrEmpty(pos2)) return false;
            if (pos1.Length < 2 || pos2.Length < 2) return false;
            if (!int.TryParse(pos1.Substring(1), out var num1)) return false;
            if (!int.TryParse(pos2.Substring(1), out var num2)) return false;
            // 数字部分必须相同（同一列）
            if (num1 != num2) return false;
            // 字母部分必须相邻（A → B → C …）
            return pos2[0] - pos1[0] == 1;
        }

        /// <summary>
        /// 获取孔位的行（字母）index，例："A06" → 0，"C06" → 2
        /// </summary>
        private static int GetHoleLetterIndex(string holePos)
        {
            if (string.IsNullOrEmpty(holePos) || holePos.Length < 2) return -1;
            return holePos.Substring(0, 1).ToCharArray()[0] - 'A';
        }

        /// <summary>
        /// 解析Excel数据（新模板：A~H列）
        /// 列映射：A=引物名称, B=源盘名, C=源盘类型, D=源位置, E=靶盘名, F=靶盘类型, G=靶位置, H=体积
        /// </summary>
        /// <summary>
        /// 解析Excel数据（新模板：A~H列，第2行起数据）
        /// A=引物名称, B=源盘名, C=源盘耗材类型, D=源位置序号, E=靶盘名, F=靶盘耗材类型, G=靶位置序号, H=体积
        /// </summary>
        /// <summary>
        /// 解析Excel数据（新模板：A~H列，第2行起数据）
        /// A=引物名称, B=源盘名, C=源盘耗材类型, D=源位置序号, E=靶盘名, F=靶盘耗材类型, G=靶位置序号, H=体积
        /// </summary>
        private bool ParseDataFromExcel(string filePath)
        {
            using (Workbook workbook = new Workbook())
            {
                try { workbook.LoadFromFile(filePath); }
                catch (Exception e)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Pls_Close_Excel_File_First"));
                    LogHelper.Error(e.StackTrace);
                    return false;
                }

                Worksheet ws;
                try { ws = workbook.Worksheets[0]; }
                catch (Exception ex)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Excel_Must_Be_Xlsx_File_Or_File_Destroy"));
                    LogHelper.Error(ex.StackTrace);
                    return false;
                }

                seqList.Clear();

                // ── Excel列常量（1-based）──
                const int primerLabelCol = 1;  // A: primerlabel（引物名称，EP管架时逐管扫码用）
                const int srcLabelCol = 2;  // B: Source Labware Label（源盘耗材名）
                const int srcTypeCol = 3;  // C: Source Labware Type（源盘耗材类型）
                const int srcPosCol = 4;  // D: Source Position（源位置序号，1-based）
                const int dstLabelCol = 5;  // E: Destination Labware Label（靶盘耗材名）
                const int dstTypeCol = 6;  // F: Destination Labware Type（靶盘耗材类型）
                const int dstPosCol = 7;  // G: Destination Position（靶位置序号）
                const int volumeCol = 8;  // H: Volume（体积）

                // ── 盘面布局常量 ──
                
                int totalTemplateCount = ParamsHelper.Layout.ColCount * ParamsHelper.Layout.RowCount;
                const int headUsedIndex = 0;
                var a1Pos = ParamsHelper.CommonSettingList[headUsedIndex].A1Pos;

                var tipTemplateConsumableType = ParamsHelper.CommonSettingList[headUsedIndex]
                    .Consumables.FirstOrDefault(c => c.IsTipBox);
                if (tipTemplateConsumableType == null)
                {
                    Dispatcher.Invoke(() => MessageBox.Show(
                        (string)this.FindResource("Prompt_Import_Excel_Group_Name_Not_Exist")));
                    return false;
                }
                int tipBoxCapacity = tipTemplateConsumableType.RowCount * tipTemplateConsumableType.ColCount;

                // ── 第一遍：收集所有有效数据行 ──
                var dataRows = new List<(int row, string primerLabel, string srcLabel, string srcType,
                    string srcPos, string dstLabel, string dstType, string dstPos, decimal volume)>();
                for (int r = 2; ; r++)
                {
                    var srcLabel = ws.Range[r, srcLabelCol].Text?.Trim() ?? "";
                    var dstLabel = ws.Range[r, dstLabelCol].Text?.Trim() ?? "";
                    if (string.IsNullOrEmpty(srcLabel) && string.IsNullOrEmpty(dstLabel)) break;
                    if (string.IsNullOrEmpty(srcLabel) || string.IsNullOrEmpty(dstLabel)) continue;

                    var srcPosStr = ws.Range[r, srcPosCol].Value?.Trim() ?? "";
                    var dstPosStr = ws.Range[r, dstPosCol].Value?.Trim() ?? "";
                    var volStr = ws.Range[r, volumeCol].Value?.Trim() ?? "";
                    if (string.IsNullOrEmpty(srcPosStr) || string.IsNullOrEmpty(dstPosStr) || string.IsNullOrEmpty(volStr))
                        continue;

                    var primerLabel = ws.Range[r, primerLabelCol].Text?.Trim() ?? "";  // A列，允许为空
                    var srcType = ws.Range[r, srcTypeCol].Text?.Trim() ?? "";
                    var dstType = ws.Range[r, dstTypeCol].Text?.Trim() ?? "";
                    dataRows.Add((r, primerLabel, srcLabel, srcType, srcPosStr, dstLabel, dstType, dstPosStr, decimal.Parse(volStr)));
                }

                if (dataRows.Count == 0)
                {
                    Dispatcher.Invoke(() => MessageBox.Show(
                        (string)this.FindResource("Prompt_Import_Excel_Must_Not_Be_Empty")));
                    return false;
                }

                //// ══════════════════════════════════════════════════════════════
                //// ── 分组：可以一次执行的行合并为一个多通道移液组（= 1 条Seq）──
                ////   合并规则：
                ////     ①源孔整体连续（跨源盘也算，只看孔位连续：例 A06→B06→C06）
                ////     ②靶孔整体连续（跨靶盘也算，只看孔位连续：例 A01→B01→C01）
                ////     ③源盘换盘时耗材类型必须相同；靶盘换盘时耗材类型必须相同
                ////     ④通道数不超过移液头通道数
                ////   ⇒ 同一靶盘可跨 1~8 个源盘合成 1 条Seq（一次吸液 → 一次喷液）
                ////   ⇒ 同一源盘可跨 1~8 个靶盘合成 1 条Seq（一次吸液 → 逐盘喷液）
                //// ══════════════════════════════════════════════════════════════
                //var maxChannelCount = ParamsHelper.HeadList[headUsedIndex].ChannelRow * ParamsHelper.HeadList[headUsedIndex].ChannelCol;
                //// groupRowIndexList[组号] = 该组包含的行下标
                //var groupRowIndexList = new List<List<int>>();
                //{
                //    var currentGroup = new List<int>();
                //    for (int i = 0; i < dataRows.Count; i++)
                //    {
                //        var cur = dataRows[i];
                //        if (currentGroup.Count > 0)
                //        {
                //            var prev = dataRows[currentGroup[currentGroup.Count - 1]];
                //            bool canExtend = true;
                //            // ④通道数超限
                //            if (currentGroup.Count >= maxChannelCount)
                //                canExtend = false;
                //            // ①源孔必须整体连续（跨源盘也算）
                //            if (!IsVerticalAdjacentHole(prev.srcPos, cur.srcPos))
                //                canExtend = false;
                //            // ②靶孔必须整体连续（跨靶盘也算）
                //            if (!IsVerticalAdjacentHole(prev.dstPos, cur.dstPos))
                //                canExtend = false;
                //            // ③源盘换盘时，耗材类型必须相同
                //            if (!prev.srcLabel.Equals(cur.srcLabel) &&
                //                !string.Equals(prev.srcType, cur.srcType, StringComparison.OrdinalIgnoreCase))
                //                canExtend = false;
                //            // ③靶盘换盘时，耗材类型必须相同
                //            if (!prev.dstLabel.Equals(cur.dstLabel) &&
                //                !string.Equals(prev.dstType, cur.dstType, StringComparison.OrdinalIgnoreCase))
                //                canExtend = false;
                //            if (!canExtend)
                //            {
                //                groupRowIndexList.Add(currentGroup);
                //                currentGroup = new List<int>();
                //            }
                //        }
                //        currentGroup.Add(i);
                //    }
                //    if (currentGroup.Count > 0)
                //        groupRowIndexList.Add(currentGroup);
                //}

                //// 盘名 → 耗材类型（同一盘名的类型已在前面的校验中保证一致）
                //var labelTypeMap = new Dictionary<string, string>();
                //foreach (var r in dataRows)
                //{
                //    if (!labelTypeMap.ContainsKey(r.srcLabel)) labelTypeMap[r.srcLabel] = r.srcType;
                //    if (!labelTypeMap.ContainsKey(r.dstLabel)) labelTypeMap[r.dstLabel] = r.dstType;
                //}
                // ══════════════════════════════════════════════════════════════
                // ── 耗材类型解析（盘名 → 耗材类型）──
                //   与原逻辑一致：类型名与参数里的组名完全匹配（区分大小写）
                // ══════════════════════════════════════════════════════════════
                var srcConsumableMap = new Dictionary<string, Consumable>();
                var dstConsumableMap = new Dictionary<string, Consumable>();
                foreach (var r in dataRows)
                {
                    // 源盘耗材类型
                    if (!srcConsumableMap.ContainsKey(r.srcLabel))
                    {
                        var c = ConsumableHelper.GetConsumableType(headUsedIndex, r.srcType, false);
                        if (c == null)
                        {
                            Dispatcher.Invoke(() => MessageBox.Show(
                                (string)this.FindResource("Prompt_Import_Excel_Group_Name_Not_Exist")));
                            return false;
                        }
                        srcConsumableMap[r.srcLabel] = c;
                    }
                    // 靶盘耗材类型
                    if (!dstConsumableMap.ContainsKey(r.dstLabel))
                    {
                        var c = ConsumableHelper.GetConsumableType(headUsedIndex, r.dstType, false);
                        if (c == null)
                        {
                            Dispatcher.Invoke(() => MessageBox.Show(
                                (string)this.FindResource("Prompt_Import_Excel_Group_Name_Not_Exist")));
                            return false;
                        }
                        dstConsumableMap[r.dstLabel] = c;
                    }
                }

                // ══════════════════════════════════════════════════════════════
                // ── 移液头通道几何 ──
                //   通道沿Y轴（孔位字母行方向）排列，通道1在基准位，通道c依次向下排开
                //   行步距（通道间距 ÷ 耗材行孔距）：
                //     ①变距耗材（VariableDistanceStep≠0，如EP管架）：孔距>9mm，
                //       变距后通道间距=该耗材孔距 → 步距1，逐行直接对齐，不错位
                //     ②不变距耗材：通道间距=移液头最小间距 ChannelStep(9mm)
                //       384板(4.5mm) → 9/4.5=2 → 通道隔行（错位移液）
                //       96板(9mm)   → 9/9=1   → 通道逐行
                // ══════════════════════════════════════════════════════════════
                // 通道实际间距(mm)
                decimal GetChannelSpacing(Consumable c)
                {
                    // 变距耗材：变距后通道间距 = 该耗材孔距
                    if (c.VariableDistanceStep != 0) return c.HoleStep.Y;
                    // 不变距耗材：移液头最小间距
                    return ParamsHelper.HeadList[headUsedIndex].ChannelStep;
                }
                // 行步距（整数倍）；0 = 该耗材不能多通道
                int GetRowStep(Consumable c)
                {
                    if (c.HoleStep.Y <= 0) return 0;
                    // 变距耗材：变距后通道间距=孔距 → 步距1，直接对齐
                    if (c.VariableDistanceStep != 0) return 1;
                    var ratio = ParamsHelper.HeadList[headUsedIndex].ChannelStep / c.HoleStep.Y;
                    if (ratio < 1) return 0;
                    if (Math.Abs(ratio - Math.Round(ratio)) > 0.0001m) return 0;
                    return (int)Math.Round(ratio);
                }
                // 通道排布方向：取枪头顺序“从上到下”为 +1
                int GetChannelRowSign()
                {
                    return ParamsHelper.CommonSettingList[headUsedIndex].TakeTipLeft2Right ? 1 : -1;
                }
                // 通道channel相对基准孔的Y偏移（单位：孔行数，可为小数）
                decimal GetChannelYOffset(Consumable c, int channel)
                {
                    if (c.HoleStep.Y <= 0) return 0;
                    return -(channel - 1) * GetChannelSpacing(c) / c.HoleStep.Y * GetChannelRowSign();
                }
                // 解析孔位 → 行index（字母）、列index（数字）
                bool TryParseHolePos(string holePos, Consumable c, out int rowIndex, out int colIndex)
                {
                    rowIndex = 0; colIndex = 0;
                    if (string.IsNullOrEmpty(holePos) || holePos.Length < 2) return false;
                    if (!int.TryParse(holePos.Substring(1), out var num)) return false;
                    rowIndex = char.ToUpper(holePos[0]) - 'A';
                    colIndex = num - 1;
                    return rowIndex >= 0 && rowIndex < c.RowCount && colIndex >= 0 && colIndex < c.ColCount;
                }

                // ══════════════════════════════════════════════════════════════
                // ── 分组：一条Seq = 一次取枪头（最多8个通道）──
                //   ①优先“多通道对齐”：靶孔同盘同列、行号等差=行步距 → 一次喷完
                //      例：384板 A01/C01/E01…（步距2）→ 通道1~8隔行错位一次喷完
                //      例：96板 A01/B01/C01…（步距1）→ 通道1~6一次喷完
                //      例：EP管架 A1/B1…（变距后步距1）→ 通道1~2一次喷完
                //   ②靶孔无法对齐（同行多列等横向排列）→ 逐通道单吸单喷
                //      （仍然一次取N个枪头，各通道独立使用）
                // ══════════════════════════════════════════════════════════════
                var maxChannelCount = ParamsHelper.HeadList[headUsedIndex].ChannelRow * ParamsHelper.HeadList[headUsedIndex].ChannelCol;
                // groupRowIndexList[组号] = 该组包含的行下标（顺序 = 通道顺序）
                var groupRowIndexList = new List<List<int>>();
                {
                    var used = new bool[dataRows.Count];
                    var groupAnchorIndexList = new List<int>();
                    // ①多通道对齐分组
                    for (int i = 0; i < dataRows.Count; i++)
                    {
                        if (used[i]) continue;
                        var anchor = dataRows[i];
                        var dstC = dstConsumableMap[anchor.dstLabel];
                        var dstStep = GetRowStep(dstC);
                        if (dstStep <= 0) continue;
                        if (!TryParseHolePos(anchor.dstPos, dstC, out var aRow, out var aCol)) continue;
                        var sign = GetChannelRowSign();
                        var group = new List<int>();
                        for (int ch = 1; ch <= maxChannelCount; ch++)
                        {
                            var wantRow = aRow + (ch - 1) * dstStep * sign;
                            if (wantRow < 0 || wantRow >= dstC.RowCount) break;
                            var found = -1;
                            for (int j = 0; j < dataRows.Count; j++)
                            {
                                if (used[j]) continue;
                                var r = dataRows[j];
                                if (!r.dstLabel.Equals(anchor.dstLabel)) continue;
                                if (!TryParseHolePos(r.dstPos, dstC, out var rr, out var cc)) continue;
                                if (rr == wantRow && cc == aCol) { found = j; break; }
                            }
                            if (found < 0) break;
                            used[found] = true;
                            group.Add(found);
                        }
                        // 2行以上才算多通道分组（1行的留给逐通道分组）
                        if (group.Count >= 2)
                        {
                            groupRowIndexList.Add(group);
                            groupAnchorIndexList.Add(i);
                        }
                        else
                        {
                            foreach (var gi in group) used[gi] = false;
                        }
                    }
                    // ②剩余行（无法对齐）→ 逐通道分组（按Excel顺序，每组最多8行）
                    var singleGroup = new List<int>();
                    for (int i = 0; i < dataRows.Count; i++)
                    {
                        if (used[i]) continue;
                        used[i] = true;
                        singleGroup.Add(i);
                        if (singleGroup.Count >= maxChannelCount)
                        {
                            groupRowIndexList.Add(singleGroup);
                            groupAnchorIndexList.Add(i);
                            singleGroup = new List<int>();
                        }
                    }
                    if (singleGroup.Count > 0)
                    {
                        groupRowIndexList.Add(singleGroup);
                        groupAnchorIndexList.Add(dataRows.Count);
                    }
                    // 按锚点顺序排列（保持Excel大致顺序）
                    var order = Enumerable.Range(0, groupRowIndexList.Count)
                                         .OrderBy(x => groupAnchorIndexList[x]).ToList();
                    groupRowIndexList = order.Select(x => groupRowIndexList[x]).ToList();
                }

                // 盘名 → 耗材类型（同一盘名的类型已在前面的校验中保证一致）
                var labelTypeMap = new Dictionary<string, string>();
                foreach (var kv in srcConsumableMap) labelTypeMap[kv.Key] = kv.Value.GroupName;
                foreach (var kv in dstConsumableMap) labelTypeMap[kv.Key] = kv.Value.GroupName;

                // 取某一组涉及的全部盘（源盘、靶盘都可能有多个）
                // 注意顺序：先排所有源盘，再排所有靶盘（与原逻辑一致，界面盘位顺序不变）
                List<string> GetGroupPlateLabelList(List<int> groupRowIndex)
                {
                    var list = new List<string>();
                    // 源盘（按出现顺序）
                    foreach (var ri in groupRowIndex)
                    {
                        var r = dataRows[ri];
                        if (!list.Contains(r.srcLabel)) list.Add(r.srcLabel);
                    }
                    // 靶盘（按出现顺序）
                    foreach (var ri in groupRowIndex)
                    {
                        var r = dataRows[ri];
                        if (!list.Contains(r.dstLabel)) list.Add(r.dstLabel);
                    }
                    return list;
                }

                /**
                 * 校验
                 */
                var sourceLabelTypeMap = new Dictionary<string, (string type, int row)>();
                var targetLabelTypeMap = new Dictionary<string, (string type, int row)>();
                foreach (var row in dataRows)
                {
                    if (sourceLabelTypeMap.TryGetValue(row.srcLabel, out var srcExist))
                    {
                        if (!string.Equals(srcExist.type, row.srcType, StringComparison.OrdinalIgnoreCase))
                        {
                            Dispatcher.Invoke(() => MessageBox.Show(
                                $"Excel数据错误：源盘名“{row.srcLabel}”在第{srcExist.row}行和第{row.row}行对应了不同的源盘类型（“{srcExist.type}” / “{row.srcType}”），请检查C列。"));
                            return false;
                        }
                    }
                    else
                    {
                        sourceLabelTypeMap[row.srcLabel] = (row.srcType, row.row);
                    }

                    if (targetLabelTypeMap.TryGetValue(row.dstLabel, out var dstExist))
                    {
                        if (!string.Equals(dstExist.type, row.dstType, StringComparison.OrdinalIgnoreCase))
                        {
                            Dispatcher.Invoke(() => MessageBox.Show(
                                $"Excel数据错误：靶盘名“{row.dstLabel}”在第{dstExist.row}行和第{row.row}行对应了不同的靶盘类型（“{dstExist.type}” / “{row.dstType}”），请检查F列。"));
                            return false;
                        }
                    }
                    else
                    {
                        targetLabelTypeMap[row.dstLabel] = (row.dstType, row.row);
                    }
                }


                // ══════════════════════════════════════════════════════════════
                // ── 动态分配轮次与盘位（按输入行顺序逐行贪心分配） ──
                //    保证同一行的 srcLabel 和 dstLabel 必须属于同一轮
                // ══════════════════════════════════════════════════════════════

                int totalTipBoxCount = Math.Min(
                    ConstantsUtils.TipTemplateIndexList.Count,
                    (dataRows.Count + tipBoxCapacity - 1) / tipBoxCapacity);
                var tipIndexSet = new HashSet<int>(ConstantsUtils.TipTemplateIndexList.Take(totalTipBoxCount));

                //// 盘位21（index=20）固定作为退枪头位置，源盘/靶盘不可占用
                //var availablePlateSlots = Enumerable.Range(0, totalTemplateCount)
                //    .Where(idx => !tipIndexSet.Contains(idx) && idx != ConstantsUtils.ReleaseTipTemplateIndex)
                //    .ToList();
                var availablePlateSlots = Enumerable.Range(0, totalTemplateCount)
                    .Where(idx => !tipIndexSet.Contains(idx))
                    .ToList();
                int maxPlatesPerRound = availablePlateSlots.Count;

                if (maxPlatesPerRound == 0)
                {
                    Dispatcher.Invoke(() => MessageBox.Show(
                        (string)this.FindResource("Prompt_Pls_Check_Excel_And_Consumable_Info")));
                    return false;
                }

                // 按组贪心分配：生成 roundPlateTemplateIndexMap 和 groupRound
                var roundPlateTemplateIndexMap = new List<Dictionary<string, int>>();
                var groupRound = new int[groupRowIndexList.Count];

                //{
                //    var currentPlateMap = new Dictionary<string, int>();
                //    int currentSlotIndex = 0;
                //    int currentRound = 1;

                //    for (int g = 0; g < groupRowIndexList.Count; g++)
                //    {
                //        var src = dataRows[groupRowIndexList[g][0]].srcLabel;
                //        var dst = dataRows[groupRowIndexList[g][0]].dstLabel;

                //        int slotsNeeded = 0;
                //        if (!currentPlateMap.ContainsKey(src)) slotsNeeded++;
                //        if (!currentPlateMap.ContainsKey(dst) && dst != src) slotsNeeded++;

                //        if (currentSlotIndex + slotsNeeded > maxPlatesPerRound)
                //        {
                //            roundPlateTemplateIndexMap.Add(currentPlateMap);
                //            currentPlateMap = new Dictionary<string, int>();
                //            currentSlotIndex = 0;
                //            currentRound++;
                //        }

                //        if (!currentPlateMap.ContainsKey(src))
                //        {
                //            if (currentSlotIndex >= availablePlateSlots.Count)
                //            {
                //                // 再次开新轮（保险）
                //                roundPlateTemplateIndexMap.Add(currentPlateMap);
                //                currentPlateMap = new Dictionary<string, int>();
                //                currentSlotIndex = 0;
                //                currentRound++;
                //            }
                //            currentPlateMap[src] = availablePlateSlots[currentSlotIndex++];
                //        }

                //        if (!currentPlateMap.ContainsKey(dst) && dst != src)
                //        {
                //            if (currentSlotIndex >= availablePlateSlots.Count)
                //            {
                //                roundPlateTemplateIndexMap.Add(currentPlateMap);
                //                currentPlateMap = new Dictionary<string, int>();
                //                currentSlotIndex = 0;
                //                currentRound++;
                //            }
                //            currentPlateMap[dst] = availablePlateSlots[currentSlotIndex++];
                //        }

                //        groupRound[g] = currentRound;
                //    }

                //    if (currentPlateMap.Count > 0)
                //        roundPlateTemplateIndexMap.Add(currentPlateMap);
                //}
                {
                    // 耗材类型 → 占用盘位属性（ESpan）缓存
                    var consumableSpanCache = new Dictionary<string, ESpan>();
                    // 取耗材的占用盘位属性
                    ESpan GetConsumableSpan(string consumableTypeName)
                    {
                        if (!consumableSpanCache.TryGetValue(consumableTypeName, out var span))
                        {
                            var consumableType = ConsumableHelper.GetConsumableType(headUsedIndex, consumableTypeName, false);
                            span = consumableType != null ? consumableType.TemplateOccupySpan : ESpan.One;
                            consumableSpanCache[consumableTypeName] = span;
                        }
                        return span;
                    }

                    int groupIndex = 0;
                    int currentRound = 1;
                    while (groupIndex < groupRowIndexList.Count)
                    {
                        // ── ① 试算：本轮能装下哪些组 ──
                        //    EP管架（占2行×2列）按本轮EP个数预留专用盘位；
                        //    本轮没有EP管架时，EP专用盘位照常当普通盘位使用。
                        var roundLabelSet = new HashSet<string>();
                        int roundPlateCount = 0;
                        int roundEpCount = 0;
                        int roundEnd = groupIndex;
                        while (roundEnd < groupRowIndexList.Count)
                        {
                            var newLabelList = new List<string>();
                            int needCount = 0;
                            int needEpCount = 0;
                            // 本组涉及的盘（源盘可能多个 + 靶盘）
                            foreach (var label in GetGroupPlateLabelList(groupRowIndexList[roundEnd]))
                            {
                                if (roundLabelSet.Contains(label) || newLabelList.Contains(label))
                                    continue;
                                newLabelList.Add(label);
                                needCount++;
                                if (GetConsumableSpan(labelTypeMap[label]) == ESpan.Three) needEpCount++;
                            }

                            int epCount = roundEpCount + needEpCount;
                            // EP专用盘位只有4个，超过就放到下一轮
                            if (epCount > ConstantsUtils.EPTemplateIndexList.Count)
                                break;
                            // 本轮EP管架连带占用的盘位数
                            int epReservedCount = ConstantsUtils.GetEPTemplateReservedIndexList(epCount).Count;
                            // 本轮能放的盘数 = 普通盘可用数 + EP盘位数
                            int canPlaceCount = availablePlateSlots.Count - epReservedCount + epCount;
                            if (roundPlateCount + needCount > canPlaceCount)
                                break;

                            foreach (var label in newLabelList) roundLabelSet.Add(label);
                            roundPlateCount += needCount;
                            roundEpCount = epCount;
                            roundEnd++;
                        }
                        if (roundEnd == groupIndex)
                            roundEnd = groupIndex + 1; // 保险：每轮至少放一组

                        // ── ② 本轮盘位分配：先分EP管架，再分普通耗材 ──
                        var currentPlateMap = new Dictionary<string, int>();
                        // 本轮已占用盘位（含EP管架连带覆盖的盘位）
                        var currentUsedSlotSet = new HashSet<int>();
                        // 本轮已用EP管架个数（决定用第几个EP专用盘位）
                        int usedEPCount = 0;

                        // 取EP专用盘位：按顺序，第N个EP管架用第N个EP专用盘位
                        int TakeEPSlot()
                        {
                            if (usedEPCount >= ConstantsUtils.EPTemplateIndexList.Count)
                                return -1;
                            var anchor = ConstantsUtils.EPTemplateIndexList[usedEPCount];
                            foreach (var idx in ConstantsUtils.GetEPTemplateCoverIndexList(anchor))
                                currentUsedSlotSet.Add(idx);
                            usedEPCount++;
                            return anchor;
                        }

                        // 取普通耗材盘位
                        int TakeNormalSlot()
                        {
                            foreach (var idx in availablePlateSlots)
                            {
                                if (currentUsedSlotSet.Contains(idx))
                                    continue;
                                currentUsedSlotSet.Add(idx);
                                return idx;
                            }
                            return -1;
                        }

                        // ②a 先分EP管架（占EP专用盘位，并连带占用其覆盖的盘位）
                        for (int gi = groupIndex; gi < roundEnd; gi++)
                        {
                            var row = dataRows[groupRowIndexList[gi][0]];
                            foreach (var label in GetGroupPlateLabelList(groupRowIndexList[gi]))
                            {
                                if (currentPlateMap.ContainsKey(label))
                                    continue;
                                if (GetConsumableSpan(labelTypeMap[label]) != ESpan.Three)
                                    continue;
                                var slot = TakeEPSlot();
                                if (slot < 0)
                                    slot = TakeNormalSlot();
                                if (slot < 0)
                                {
                                    Dispatcher.Invoke(() => MessageBox.Show($"导入错误：第{row.row}行EP管架盘位分配失败，请检查盘面配置。"));
                                    return false;
                                }
                                currentPlateMap[label] = slot;
                            }
                        }

                        // ②b 再分普通耗材（避开EP管架已占用的盘位）
                        for (int gi = groupIndex; gi < roundEnd; gi++)
                        {
                            var row = dataRows[groupRowIndexList[gi][0]];
                            foreach (var label in GetGroupPlateLabelList(groupRowIndexList[gi]))
                            {
                                if (currentPlateMap.ContainsKey(label))
                                    continue;
                                if (GetConsumableSpan(labelTypeMap[label]) == ESpan.Three)
                                    continue;
                                var slot = TakeNormalSlot();
                                if (slot < 0)
                                {
                                    Dispatcher.Invoke(() => MessageBox.Show($"导入错误：第{row.row}行源/靶盘盘位分配失败，请检查盘面配置。"));
                                    return false;
                                }
                                currentPlateMap[label] = slot;
                            }
                        }

                        roundPlateTemplateIndexMap.Add(currentPlateMap);
                        for (int gi = groupIndex; gi < roundEnd; gi++)
                            groupRound[gi] = currentRound;

                        groupIndex = roundEnd;
                        currentRound++;
                    }
                }

                int maxRound = roundPlateTemplateIndexMap.Count;

                // 为每组生成枪头盒盘位（全局游标跨轮连续，按整组枪头数消耗）
                var groupTipTemplateIndex = new int[groupRowIndexList.Count];
                int globalTipConsumed = 0;
                for (int g = 0; g < groupRowIndexList.Count; g++)
                {
                    int tipCount = groupRowIndexList[g].Count;
                    // 一组要同时取 N 个枪头，必须整组取自同一个枪头盒；
                    // 若本组跨过盒边界（盒里剩余枪头不够本组用），整组落到下一个盒子。
                    // 所以按“本组最后一个枪头”所在的盒子来分配。
                    int slot = (globalTipConsumed + tipCount - 1) / tipBoxCapacity;
                    int candidateIdx = slot % ConstantsUtils.TipTemplateIndexList.Count;
                    groupTipTemplateIndex[g] = ConstantsUtils.TipTemplateIndexList[candidateIdx];
                    globalTipConsumed += tipCount;
                }

                // ── 第二遍：逐组生成 Seq（一组 = 一条 Seq = 一次多通道移液）──
                for (int groupIndex = 0; groupIndex < groupRowIndexList.Count; groupIndex++)
                {
                    var rowIndexList = groupRowIndexList[groupIndex];
                    var row = dataRows[rowIndexList[0]];
                    // 本组通道数（= 本组行数）
                    int channelCount = rowIndexList.Count;
                    try
                    {
                        int round = groupRound[groupIndex];
                        if (round <= 0 || round > roundPlateTemplateIndexMap.Count)
                        {
                            Dispatcher.Invoke(() => MessageBox.Show($"导入错误：第{row.row}行的轮次分配异常（round={round}），请检查Excel。"));
                            return false;
                        }

                        var plateMap = roundPlateTemplateIndexMap[round - 1];
                        int tipTemplateIndex = groupTipTemplateIndex[groupIndex];

                        //var srcConsumableType = ConsumableHelper.GetConsumableType(headUsedIndex, row.srcType, false);
                        //if (srcConsumableType == null)
                        //{
                        //    Dispatcher.Invoke(() => MessageBox.Show(
                        //        (string)this.FindResource("Prompt_Import_Excel_Group_Name_Not_Exist")));
                        //    return false;
                        //}
                        //var dstConsumableType = ConsumableHelper.GetConsumableType(headUsedIndex, row.dstType, false);
                        //if (dstConsumableType == null)
                        //{
                        //    Dispatcher.Invoke(() => MessageBox.Show(
                        //        (string)this.FindResource("Prompt_Import_Excel_Group_Name_Not_Exist")));
                        //    return false;
                        //}
                        var srcConsumableType = srcConsumableMap[row.srcLabel];
                        var dstConsumableType = dstConsumableMap[row.dstLabel];

                        // 防御性检查：确保本轮 plateMap 包含 src 与 dst
                        if (!plateMap.ContainsKey(row.srcLabel) || !plateMap.ContainsKey(row.dstLabel))
                        {
                            Dispatcher.Invoke(() => MessageBox.Show($"导入错误：第{row.row}行的盘位分配不完整（src={row.srcLabel}, dst={row.dstLabel}），请检查Excel或重新分配轮次。"));
                            return false;
                        }

                        int sourceTemplateIndex = plateMap[row.srcLabel];
                        int targetTemplateIndex = plateMap[row.dstLabel];

                        //// 源孔、靶孔、体积
                        //var sourceHoleIndexList = new List<HoleIndex>();
                        //var targetHoleIndexList = new List<HoleIndex>();
                        //var volumeEachList = new List<Volume>();
                        //// 每个靶孔对应的靶盘盘位Index、盘名（跨靶盘时各靶盘不同）
                        //var targetTemplateIndexList = new List<int>();
                        //var targetTemplateNameList = new List<string>();
                        //// 源盘分组（一个Seq可能跨多个源盘吸液）
                        //var sourceGroupList = new List<SeqSourceGroup>();
                        //// 靶盘分组（一个Seq可能跨多个靶盘喷液）
                        //var targetGroupList = new List<SeqTargetGroup>();
                        //// 基准孔位置：组内首行的源孔、靶孔（各盘通用，通道1对准它）
                        ////   例：首行源孔 A06 → 基准孔 A06；首行靶孔 A01 → 基准孔 A01
                        //var refSrcHolePosStr = dataRows[rowIndexList[0]].srcPos;
                        //var refDstHolePosStr = dataRows[rowIndexList[0]].dstPos;
                        //SeqSourceGroup currentSourceGroup = null;
                        //SeqTargetGroup currentTargetGroup = null;
                        //string currentSrcLabel = "";
                        //string currentDstLabel = "";
                        //int channelNo = 0;
                        //foreach (var ri in rowIndexList)
                        //{
                        //    var r = dataRows[ri];
                        //    var srcHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, srcConsumableType, r.srcPos);
                        //    var dstHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, dstConsumableType, r.dstPos);
                        //    sourceHoleIndexList.Add(srcHoleIndex);
                        //    targetHoleIndexList.Add(dstHoleIndex);
                        //    volumeEachList.Add(new Volume { Original = r.volume });
                        //    targetTemplateIndexList.Add(plateMap[r.dstLabel]);
                        //    targetTemplateNameList.Add(r.dstLabel);
                        //    channelNo++;
                        //    // 源盘变了 → 新建一个源盘分组
                        //    if (!currentSrcLabel.Equals(r.srcLabel))
                        //    {
                        //        currentSrcLabel = r.srcLabel;
                        //        currentSourceGroup = new SeqSourceGroup
                        //        {
                        //            TemplateName = r.srcLabel,
                        //            TemplateIndex = plateMap[r.srcLabel],
                        //            ConsumableType = srcConsumableType,
                        //        };
                        //        sourceGroupList.Add(currentSourceGroup);
                        //    }
                        //    currentSourceGroup.ChannelList.Add(channelNo);
                        //    currentSourceGroup.HoleIndexList.Add(srcHoleIndex);
                        //    // 靶盘变了 → 新建一个靶盘分组
                        //    if (!currentDstLabel.Equals(r.dstLabel))
                        //    {
                        //        currentDstLabel = r.dstLabel;
                        //        currentTargetGroup = new SeqTargetGroup
                        //        {
                        //            TemplateName = r.dstLabel,
                        //            TemplateIndex = plateMap[r.dstLabel],
                        //            ConsumableType = dstConsumableType,
                        //        };
                        //        targetGroupList.Add(currentTargetGroup);
                        //    }
                        //    currentTargetGroup.ChannelList.Add(channelNo);
                        //    currentTargetGroup.HoleIndexList.Add(dstHoleIndex);
                        //}
                        //// 每个源盘分组的吸液基准孔（通道1对准的孔，各源盘通用）
                        //foreach (var sg in sourceGroupList)
                        //{
                        //    sg.ReferenceHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, sg.ConsumableType, refSrcHolePosStr);
                        //}
                        //// 每个靶盘分组的喷液基准孔（通道1对准的孔，各靶盘通用）
                        //foreach (var tg in targetGroupList)
                        //{
                        //    tg.ReferenceHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, tg.ConsumableType, refDstHolePosStr);
                        //}
                        // 源孔、靶孔、体积（按通道顺序：通道号 = 组内行顺序）
                        var sourceHoleIndexList = new List<HoleIndex>();
                        var targetHoleIndexList = new List<HoleIndex>();
                        var volumeEachList = new List<Volume>();
                        // 每个靶孔对应的靶盘盘位Index、盘名（跨靶盘时各靶盘不同）
                        var targetTemplateIndexList = new List<int>();
                        var targetTemplateNameList = new List<string>();
                        // 源盘分组（一个Seq可能跨多个源盘吸液）
                        var sourceGroupList = new List<SeqSourceGroup>();
                        // 靶盘分组（一个Seq可能跨多个靶盘喷液）
                        var targetGroupList = new List<SeqTargetGroup>();
                        // 吸液动作组（一次吸液 = 一个动作组）
                        var absorbActionList = new List<SeqActionGroup>();
                        // 喷液动作组（一次喷液 = 一个动作组）
                        var jetActionList = new List<SeqActionGroup>();

                        int channelNo = 0;
                        foreach (var ri in rowIndexList)
                        {
                            var r = dataRows[ri];
                            var srcC = srcConsumableMap[r.srcLabel];
                            var dstC = dstConsumableMap[r.dstLabel];
                            var srcHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, srcC, r.srcPos);
                            var dstHoleIndex = ConsumableHelper.GetHoleIndex(headUsedIndex, dstC, r.dstPos);
                            sourceHoleIndexList.Add(srcHoleIndex);
                            targetHoleIndexList.Add(dstHoleIndex);
                            volumeEachList.Add(new Volume { Original = r.volume });
                            targetTemplateIndexList.Add(plateMap[r.dstLabel]);
                            targetTemplateNameList.Add(r.dstLabel);
                            channelNo++;
                            // 源盘分组（按盘分组，用于界面显示）
                            var sg = sourceGroupList.FirstOrDefault(x => x.TemplateName.Equals(r.srcLabel));
                            if (sg == null)
                            {
                                sg = new SeqSourceGroup
                                {
                                    TemplateName = r.srcLabel,
                                    TemplateIndex = plateMap[r.srcLabel],
                                    ConsumableType = srcC,
                                };
                                sourceGroupList.Add(sg);
                            }
                            sg.ChannelList.Add(channelNo);
                            sg.HoleIndexList.Add(srcHoleIndex);
                            // 靶盘分组（按盘分组，用于界面显示）
                            var tg = targetGroupList.FirstOrDefault(x => x.TemplateName.Equals(r.dstLabel));
                            if (tg == null)
                            {
                                tg = new SeqTargetGroup
                                {
                                    TemplateName = r.dstLabel,
                                    TemplateIndex = plateMap[r.dstLabel],
                                    ConsumableType = dstC,
                                };
                                targetGroupList.Add(tg);
                            }
                            tg.ChannelList.Add(channelNo);
                            tg.HoleIndexList.Add(dstHoleIndex);
                        }

                        // ── 吸液动作组：同盘同列、且 行差=(通道差)×行步距 的通道 → 一次吸液 ──
                        {
                            var usedCh = new bool[channelNo + 1];
                            for (int ch = 1; ch <= channelNo; ch++)
                            {
                                if (usedCh[ch]) continue;
                                usedCh[ch] = true;
                                var chRow = dataRows[rowIndexList[ch - 1]];
                                var srcC = srcConsumableMap[chRow.srcLabel];
                                var srcStep = GetRowStep(srcC);
                                var sign = GetChannelRowSign();
                                var posOk = TryParseHolePos(chRow.srcPos, srcC, out var c0Row, out var c0Col);
                                var gun = new List<int> { ch };
                                if (srcStep > 0 && posOk)
                                {
                                    for (int ch2 = ch + 1; ch2 <= channelNo; ch2++)
                                    {
                                        if (usedCh[ch2]) continue;
                                        var chRow2 = dataRows[rowIndexList[ch2 - 1]];
                                        if (!chRow2.srcLabel.Equals(chRow.srcLabel)) continue;
                                        if (!TryParseHolePos(chRow2.srcPos, srcC, out var c2Row, out var c2Col)) continue;
                                        if (c2Col != c0Col) continue;
                                        if (c2Row - c0Row != (ch2 - ch) * srcStep * sign) continue;
                                        gun.Add(ch2);
                                        usedCh[ch2] = true;
                                    }
                                }
                                var absorbAction = new SeqActionGroup
                                {
                                    TemplateName = chRow.srcLabel,
                                    TemplateIndex = plateMap[chRow.srcLabel],
                                    ConsumableType = srcC,
                                };
                                foreach (var gch in gun)
                                {
                                    absorbAction.ChannelList.Add(gch);
                                    absorbAction.HoleIndexList.Add(sourceHoleIndexList[gch - 1]);
                                }
                                // 基准孔 = 最小通道对应的孔；Y偏移 = 让最小通道对准基准孔
                                absorbAction.ReferenceHoleIndex = new HoleIndex
                                {
                                    OriIndex = sourceHoleIndexList[gun[0] - 1].OriIndex,
                                    YHoleOffset = GetChannelYOffset(srcC, gun[0])
                                };
                                absorbActionList.Add(absorbAction);
                            }
                        }

                        // ── 喷液动作组：同盘同列、且 行差=(通道差)×行步距 的通道 → 一次喷液 ──
                        {
                            var usedCh = new bool[channelNo + 1];
                            for (int ch = 1; ch <= channelNo; ch++)
                            {
                                if (usedCh[ch]) continue;
                                usedCh[ch] = true;
                                var chRow = dataRows[rowIndexList[ch - 1]];
                                var dstC = dstConsumableMap[chRow.dstLabel];
                                var dstStep = GetRowStep(dstC);
                                var sign = GetChannelRowSign();
                                var posOk = TryParseHolePos(chRow.dstPos, dstC, out var d0Row, out var d0Col);
                                var gun = new List<int> { ch };
                                if (dstStep > 0 && posOk)
                                {
                                    for (int ch2 = ch + 1; ch2 <= channelNo; ch2++)
                                    {
                                        if (usedCh[ch2]) continue;
                                        var chRow2 = dataRows[rowIndexList[ch2 - 1]];
                                        if (!chRow2.dstLabel.Equals(chRow.dstLabel)) continue;
                                        if (!TryParseHolePos(chRow2.dstPos, dstC, out var d2Row, out var d2Col)) continue;
                                        if (d2Col != d0Col) continue;
                                        if (d2Row - d0Row != (ch2 - ch) * dstStep * sign) continue;
                                        gun.Add(ch2);
                                        usedCh[ch2] = true;
                                    }
                                }
                                var jetAction = new SeqActionGroup
                                {
                                    TemplateName = chRow.dstLabel,
                                    TemplateIndex = plateMap[chRow.dstLabel],
                                    ConsumableType = dstC,
                                };
                                foreach (var gch in gun)
                                {
                                    jetAction.ChannelList.Add(gch);
                                    jetAction.HoleIndexList.Add(targetHoleIndexList[gch - 1]);
                                }
                                // 基准孔 = 最小通道对应的孔；Y偏移 = 让最小通道对准基准孔
                                jetAction.ReferenceHoleIndex = new HoleIndex
                                {
                                    OriIndex = targetHoleIndexList[gun[0] - 1].OriIndex,
                                    YHoleOffset = GetChannelYOffset(dstC, gun[0])
                                };
                                jetActionList.Add(jetAction);
                            }
                        }

                        seqList.Add(new Seq
                        {
                            TipTemplateIndex = tipTemplateIndex,
                            TipTemplateAssign = false,
                            TipTemplateConsumableType = tipTemplateConsumableType,
                            // 垂直头取一列枪头：行数 = 通道数，列数 = 1
                            TipChannel = new int[channelCount, 1],
                            IsTakeTip = true,

                            SourceTemplateName = row.srcLabel,
                            SourceTemplateIndex = sourceTemplateIndex,
                            SourceTemplateConsumableType = srcConsumableType,
                            SourceHoleIndexList = sourceHoleIndexList,
                            SourceGroupList = sourceGroupList,

                            TargetTemplateName = row.dstLabel,
                            TargetTemplateIndexList = targetTemplateIndexList,
                            TargetTemplateNameList = targetTemplateNameList,
                            TargetTemplateConsumableType = dstConsumableType,
                            TargetHoleIndexList = targetHoleIndexList,
                            TargetGroupList = targetGroupList,

                            // 吸液/喷液动作组（一次动作 = 一个动作组）
                            AbsorbActionList = absorbActionList,
                            JetActionList = jetActionList,

                            VolumeEachList = volumeEachList,

                            Round = round,
                            HeadUsedIndex = headUsedIndex,

                            EpTubePrimerLabel = row.primerLabel,
                        });
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show((string)this.FindResource("Prompt_Excel_Error_1") + row.row
                                      + (string)this.FindResource("Prompt_Excel_Error_2") + "：" + "");
                        LogHelper.Error(ex.StackTrace);
                        LogHelper.Error(ex.Message);
                        return false;
                    }
                }


                try
                {
                    Dispatcher.Invoke(() =>
                    {
                        tipTemplatePersistDict.Clear();
                        InitTemplates(1);
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show((string)this.FindResource("Prompt_Pls_Check_Excel_And_Consumable_Info"));
                    LogHelper.Error(ex.StackTrace);
                    return false;
                }

                return true;
            }
        }

        /// <summary>
        /// 计算多点校准
        /// </summary>
        private void CalcCalibration()
        {
            foreach (var seq in seqList)
            {
                var headIndex = seq.HeadUsedIndex;
                foreach (var volume in seq.VolumeEachList)
                {
                    volume.Calibration = Utils.DataHelper.CalibrateVol(headIndex, volume.Original);
                }
            }
        }

        /// <summary>
        /// 初始化盘位信息
        /// </summary>
        private void InitTemplates(int round = 1)
        {
            // 先清空原盘位数据
            foreach (var t in templateCanUse)
            {
                t.Children.Clear();
            }

            tipTemplateDict.Clear();
            sourceTemplateDict.Clear();
            targetTemplateDict.Clear();

            // 由于可能存在ep管架之类的占据多个盘面的耗材，所以先复位每个盘位占据盘面个数为1
            for (var i = 0; i < this.GridTemplateContainer.Children.Count; i++)
            {
                var controlTemplate = this.GridTemplateContainer.Children[i] as UserControls.ControlTemplate;
                Grid.SetRow(controlTemplate, 0);
                Grid.SetRowSpan(controlTemplate, ConstantsUtils.TemplateOccupyGridSpan);
                Grid.SetColumn(controlTemplate, 0);
                Grid.SetColumnSpan(controlTemplate, ConstantsUtils.TemplateOccupyGridSpan);
            }

            // 枪头盒、源盘、靶盘盘位标题计数器
            var tipTemplateTitleTick = 0;
            var sourceTemplateTitleTick = 0;
            var targetTemplateTitleTick = 0;
            // 只渲染当前轮次的 seq
            foreach (var seq in seqList.Where(s => s.Round == round))
            {
                // 只含有特殊指令
                if (seq.IsCmdOnly)
                    continue;

                var tipTemplateConsumableType = seq.TipTemplateConsumableType;
                var tipTemplateIndex = seq.TipTemplateIndex;
                var tipChannel = seq.TipChannel;
                var sourceTemplateConsumableType = seq.SourceTemplateConsumableType;
                var sourceTemplateIndex = seq.SourceTemplateIndex;
                // var sourceHoleIndex = seq.SourceHoleIndex;
                var sourceHoleIndexList = seq.SourceHoleIndexList; // 20250625 SourceHoleIndex改成SourceHoleIndexList
                var volumeEachList = seq.VolumeEachList;
                var targetTemplateConsumableType = seq.TargetTemplateConsumableType;
                var targetTemplateIndexList = seq.TargetTemplateIndexList;
                var targetHoleIndexList = seq.TargetHoleIndexList;
                var serialDilute = seq.SerialDilute;
                var headUsedIndex = seq.HeadUsedIndex;
                var isPumpLiquid = seq.IsPumpLiquid;
                // 是否多通道移液
                var isMultiChannel = sourceHoleIndexList.Count > 1 && targetHoleIndexList.Count > 1;
                // 多通道：孔位已由 SourceHoleIndexList / TargetHoleIndexList 显式给出，
                // 若再按 tipChannel 展开会把参考孔后面多画一个孔（A01/B01 → 多画 C01），
                // 所以多通道时改用 1x1 逐孔精确刷新
                var refreshTipChannel = isMultiChannel ? new int[1, 1] : tipChannel;

                // 枪头盘位
                if (!isPumpLiquid)
                {
                    if (!tipTemplateDict.ContainsKey(tipTemplateIndex))
                    {
                        // 设置占用盘位
                        ViewUtils.SetTemplateOccupy(headUsedIndex, this.GridTemplateContainer, tipTemplateIndex, tipTemplateConsumableType.TemplateOccupySpan);
                        tipTemplateTitleTick++;

                        ControlTemplateTip controlTemplateTip;
                        // ── 复用上一轮剩余枪头盒状态 ──
                        if (tipTemplatePersistDict.TryGetValue(tipTemplateIndex, out var persistedTip))
                        {
                            // 复用历史控件，保留已使用状态（TipBoxUsedStatus2DArray 和当前位置下拉框选中项）
                            controlTemplateTip = persistedTip;
                            controlTemplateTip.mTemplate.Title = (string)this.FindResource("TemplateTips") + tipTemplateTitleTick;
                        }
                        else
                        {
                            // 新建枪头盒控件
                            var template = new Template
                            {
                                Title = (string)this.FindResource("TemplateTips") + tipTemplateTitleTick,
                                RowCount = tipTemplateConsumableType.RowCount,
                                ColCount = tipTemplateConsumableType.ColCount,
                                Step = tipTemplateConsumableType.HoleStep,
                                A1Pos = ParamsHelper.CommonSettingList[0].A1Pos,
                                Type = ETemplateType.Tip
                            };
                            var holeTotalCount = template.RowCount * template.ColCount;
                            for (var i = 0; i < holeTotalCount; i++)
                                template.Holes.Add(new Hole { Index = i });

                            var tipBoxFlexible = TipHelper.IsTipBoxFlexible(headUsedIndex, seqList, tipTemplateConsumableType);
                            controlTemplateTip = new ControlTemplateTip(template, tipTemplateConsumableType)
                            {
                                TipBoxTemplateIndex = tipTemplateIndex,
                                TipBoxFlexible = tipBoxFlexible,
                                HeadUsedIndex = headUsedIndex
                            };
                        }

                        tipTemplateDict.Add(tipTemplateIndex, controlTemplateTip);
                        // 同步写入持久字典（供后续轮次复用）
                        tipTemplatePersistDict[tipTemplateIndex] = controlTemplateTip;
                        templateCanUse[tipTemplateIndex].Children.Add(controlTemplateTip);
                    }
                }

                // 源盘盘位
                if (!isPumpLiquid)
                {
                    var sourceTotalVolume = 0m; // 源孔所需液体量
                    for (var i = 0; i < targetHoleIndexList.Count; i++)
                    {
                        if (serialDilute)
                            sourceTotalVolume = volumeEachList[0].Original;
                        // 如果一吸多喷投入体积只有一个，就默认为相同体积，否则体积数必须等于靶孔数
                        else if (volumeEachList.Count > 1)
                            sourceTotalVolume += volumeEachList[i].Original;
                        else
                            sourceTotalVolume += volumeEachList[0].Original;
                    }
                    //if (!sourceTemplateDict.ContainsKey(sourceTemplateIndex))
                    //{
                    //    // 设置占用盘位
                    //    ViewUtils.SetTemplateOccupy(headUsedIndex, this.GridTemplateContainer, sourceTemplateIndex, sourceTemplateConsumableType.TemplateOccupySpan);

                    //    sourceTemplateTitleTick++;
                    //    var template = new Template
                    //    {
                    //        Title = (string)this.FindResource("TemplateSource") + sourceTemplateTitleTick,
                    //        SubTitle = sourceTemplateConsumableType.GroupName + ": " + seq.SourceTemplateName,
                    //        RowCount = sourceTemplateConsumableType.RowCount,
                    //        ColCount = sourceTemplateConsumableType.ColCount,
                    //        Step = sourceTemplateConsumableType.HoleStep,
                    //        A1Pos = ParamsHelper.CommonSettingList[0].A1Pos,
                    //        Type = ETemplateType.Source
                    //    };
                    //    var holeTotalCount = template.RowCount * template.ColCount; // 孔总数
                    //    for (var i = 0; i < holeTotalCount; i++)
                    //    {
                    //        template.Holes.Add(new Hole { Index = i, Capacity = 0 });
                    //    }

                    //    var controlTemplate = new ControlTemplateCommon(template, sourceTemplateConsumableType);
                    //    // controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sourceHoleIndex, tipChannel, sourceTotalVolume);
                    //    // 20250625 SourceHoleIndex改成SourceHoleIndexList
                    //    for (var j = 0; j < sourceHoleIndexList.Count; j++)
                    //    {
                    //        var sourceHoleIndex = sourceHoleIndexList[j];
                    //        // 多通道：每个源孔只显示本通道的体积；其它模式显示整孔累计体积
                    //        var sourceVolume = isMultiChannel && volumeEachList.Count > j
                    //            ? volumeEachList[j].Original
                    //            : sourceTotalVolume;
                    //        controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sourceHoleIndex, refreshTipChannel, sourceVolume);
                    //    }
                    //    sourceTemplateDict.Add(sourceTemplateIndex, controlTemplate);
                    //    templateCanUse[sourceTemplateIndex].Children.Add(controlTemplate);
                    //}
                    //else
                    //{
                    //    if (!sourceTemplateDict.TryGetValue(sourceTemplateIndex, out var controlTemplate))
                    //        return; // 该源盘位Index不存在
                    //     // controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sourceHoleIndex, tipChannel, sourceTotalVolume);
                    //     // 20250625 SourceHoleIndex改成SourceHoleIndexList
                    //    for (var j = 0; j < sourceHoleIndexList.Count; j++)
                    //    {
                    //        var sourceHoleIndex = sourceHoleIndexList[j];
                    //        // 多通道：每个源孔只显示本通道的体积；其它模式显示整孔累计体积
                    //        var sourceVolume = isMultiChannel && volumeEachList.Count > j
                    //            ? volumeEachList[j].Original
                    //            : sourceTotalVolume;
                    //        controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sourceHoleIndex, refreshTipChannel, sourceVolume);
                    //    }
                    //}
                    // 源盘列表（多源盘吸液时，一个Seq可能有多个源盘）
                    var sourceGroupViewList = seq.SourceGroupList.Count > 0
                        ? seq.SourceGroupList
                        : new List<SeqSourceGroup>
                        {
                            new SeqSourceGroup
                            {
                                TemplateName = seq.SourceTemplateName,
                                TemplateIndex = sourceTemplateIndex,
                                ConsumableType = sourceTemplateConsumableType,
                                HoleIndexList = sourceHoleIndexList
                            }
                        };
                    foreach (var sg in sourceGroupViewList)
                    {
                        var sgTemplateIndex = sg.TemplateIndex;
                        var sgConsumableType = sg.ConsumableType;
                        if (!sourceTemplateDict.ContainsKey(sgTemplateIndex))
                        {
                            // 设置占用盘位
                            ViewUtils.SetTemplateOccupy(headUsedIndex, this.GridTemplateContainer, sgTemplateIndex, sgConsumableType.TemplateOccupySpan);

                            sourceTemplateTitleTick++;
                            var template = new Template
                            {
                                Title = (string)this.FindResource("TemplateSource") + sourceTemplateTitleTick,
                                SubTitle = sgConsumableType.GroupName + ": " + sg.TemplateName,
                                RowCount = sgConsumableType.RowCount,
                                ColCount = sgConsumableType.ColCount,
                                Step = sgConsumableType.HoleStep,
                                A1Pos = ParamsHelper.CommonSettingList[0].A1Pos,
                                Type = ETemplateType.Source
                            };
                            var holeTotalCount = template.RowCount * template.ColCount; // 孔总数
                            for (var i = 0; i < holeTotalCount; i++)
                            {
                                template.Holes.Add(new Hole { Index = i, Capacity = 0 });
                            }

                            var controlTemplate = new ControlTemplateCommon(template, sgConsumableType);
                            for (var j = 0; j < sg.HoleIndexList.Count; j++)
                            {
                                // 多通道：每个源孔只显示本通道的体积；其它模式显示整孔累计体积
                                var volIndex = sg.ChannelList.Count > j ? sg.ChannelList[j] - 1 : j;
                                var sourceVolume = isMultiChannel && volumeEachList.Count > volIndex
                                    ? volumeEachList[volIndex].Original
                                    : sourceTotalVolume;
                                controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sg.HoleIndexList[j], refreshTipChannel, sourceVolume);
                            }
                            sourceTemplateDict.Add(sgTemplateIndex, controlTemplate);
                            templateCanUse[sgTemplateIndex].Children.Add(controlTemplate);
                        }
                        else
                        {
                            if (!sourceTemplateDict.TryGetValue(sgTemplateIndex, out var controlTemplate))
                                return; // 该源盘位Index不存在
                            for (var j = 0; j < sg.HoleIndexList.Count; j++)
                            {
                                // 多通道：每个源孔只显示本通道的体积；其它模式显示整孔累计体积
                                var volIndex = sg.ChannelList.Count > j ? sg.ChannelList[j] - 1 : j;
                                var sourceVolume = isMultiChannel && volumeEachList.Count > volIndex
                                    ? volumeEachList[volIndex].Original
                                    : sourceTotalVolume;
                                controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, sg.HoleIndexList[j], refreshTipChannel, sourceVolume);
                            }
                        }
                    }
                }

                // 靶盘盘位
                var targetTemplateIndexCount = targetTemplateIndexList.Count;
                for (var i = 0; i < targetTemplateIndexCount; i++)
                {
                    var targetTemplateIndex = targetTemplateIndexList[i];

                    if (!targetTemplateDict.ContainsKey(targetTemplateIndex))
                    {
                        // 设置占用盘位
                        ViewUtils.SetTemplateOccupy(headUsedIndex, this.GridTemplateContainer, targetTemplateIndex, targetTemplateConsumableType.TemplateOccupySpan);

                        targetTemplateTitleTick++;
                        var template = new Template
                        {
                            Title = (string)this.FindResource("TemplateTarget") + targetTemplateTitleTick,
                            SubTitle = targetTemplateConsumableType.GroupName + ": " + (seq.TargetTemplateNameList.Count > i ? seq.TargetTemplateNameList[i] : seq.TargetTemplateName),
                            RowCount = targetTemplateConsumableType.RowCount,
                            ColCount = targetTemplateConsumableType.ColCount,
                            Step = targetTemplateConsumableType.HoleStep,
                            A1Pos = ParamsHelper.CommonSettingList[0].A1Pos,
                            Type = ETemplateType.Target
                        };
                        var holeTotalCount = template.RowCount * template.ColCount; // 孔总数
                        for (var j = 0; j < holeTotalCount; j++)
                        {
                            template.Holes.Add(new Hole { Index = j, Capacity = 0 });
                        }

                        var controlTemplate = new ControlTemplateCommon(template, targetTemplateConsumableType);

                        // 多靶多孔
                        if (targetTemplateIndexCount > 1)
                        {
                            var targetVolumeEach = volumeEachList.Count > 1 ? volumeEachList[i] : volumeEachList[0];
                            // 多通道：每个靶孔只放本通道的体积；普通模式：靶孔体积 = 单孔体积 × 源孔数
                            var targetVolumeTotal = targetVolumeEach.Original * (isMultiChannel ? 1 : sourceHoleIndexList.Count);
                            controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, targetHoleIndexList[i], refreshTipChannel, targetVolumeTotal);
                        }
                        // 1靶多孔
                        else
                        {
                            for (var j = 0; j < targetHoleIndexList.Count; j++)
                            {
                                var targetHoleIndex = targetHoleIndexList[j];
                                var targetVolumeEach = volumeEachList.Count > 1 ? volumeEachList[j] : volumeEachList[0];
                                // 多通道：每个靶孔只放本通道的体积；普通模式：靶孔体积 = 单孔体积 × 源孔数
                                var targetVolumeTotal = targetVolumeEach.Original * (isMultiChannel ? 1 : sourceHoleIndexList.Count);
                                controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, targetHoleIndex, refreshTipChannel, targetVolumeTotal);
                            }
                        }

                        targetTemplateDict.Add(targetTemplateIndex, controlTemplate);
                        templateCanUse[targetTemplateIndex].Children.Add(controlTemplate);
                    }
                    else
                    {
                        if (!targetTemplateDict.TryGetValue(targetTemplateIndex, out var controlTemplate))
                            return; // 该靶盘位Index不存在

                        // 多靶多孔
                        if (targetTemplateIndexCount > 1)
                        {
                            var targetVolumeEach = volumeEachList.Count > 1 ? volumeEachList[i] : volumeEachList[0];
                            // 多通道：每个靶孔只放本通道的体积；普通模式：靶孔体积 = 单孔体积 × 源孔数
                            var targetVolumeTotal = targetVolumeEach.Original * (isMultiChannel ? 1 : sourceHoleIndexList.Count);
                            controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, targetHoleIndexList[i], refreshTipChannel, targetVolumeTotal);
                        }
                        // 1靶多孔
                        else
                        {
                            for (var j = 0; j < targetHoleIndexList.Count; j++)
                            {
                                var targetHoleIndex = targetHoleIndexList[j];
                                var targetVolumeEach = volumeEachList.Count > 1 ? volumeEachList[j] : volumeEachList[0];
                                // 多通道：每个靶孔只放本通道的体积；普通模式：靶孔体积 = 单孔体积 × 源孔数
                                var targetVolumeTotal = targetVolumeEach.Original * (isMultiChannel ? 1 : sourceHoleIndexList.Count);
                                controlTemplate.RefreshTemplateHolesStatus(headUsedIndex, targetHoleIndex, refreshTipChannel, targetVolumeTotal);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 取枪头 
        /// </summary>
        /// <param name="headUsedIndex">使用的移液头Index</param>
        /// <param name="tipTemplateAssign">是否指定盘位取枪头</param>
        /// <param name="tipTemplateIndex">取枪头盘位</param>
        /// <param name="consumableType">耗材类型</param>
        /// <param name="consumableTypeNext">下一个耗材类型</param>
        /// <param name="tipChannel2DArray">取枪头数量二维数组</param>
        private void ActionTakeTip(int headUsedIndex, bool tipTemplateAssign, int tipTemplateIndex, Consumable consumableType, Consumable consumableTypeNext, int[,] tipChannel2DArray)
        {
            // 全部枪头盘位
            var allTipTemplateList = tipTemplateAssign ? tipTemplateDict.Values.Where(p => p.HeadUsedIndex == headUsedIndex && p.TipBoxTemplateIndex == tipTemplateIndex).ToList() : tipTemplateDict.Values.Where(p => p.HeadUsedIndex == headUsedIndex).ToList();
            // 全部枪头盘位Index
            var allTipTemplateIndexList = tipTemplateAssign ? tipTemplateDict.Where(p => p.Value.HeadUsedIndex == headUsedIndex && p.Value.TipBoxTemplateIndex == tipTemplateIndex).Select(p => p.Key).ToList() : tipTemplateDict.Where(p => p.Value.HeadUsedIndex == headUsedIndex).Select(p => p.Key).ToList();
            // 本次所用的枪头行、列index列表
            var tipUsedIndexThisTimeList = new List<RowCol>();
            // 用到的枪头盘位Index
            var tipTemplateUsedIndex = tipTemplateIndex;
            // 取枪头开始Index
            var tipTakeStartIndex = new HoleIndex();
            // 是否有足够的枪头数
            var isTipCountEnough = false;
            // 下一个取枪头位置
            var nextTipIndex = 0;

            // 计算取枪头信息
            nextTipIndex = TipHelper.CalcTipPos(headUsedIndex, consumableType, tipChannel2DArray, allTipTemplateList, ref tipTemplateUsedIndex, ref tipUsedIndexThisTimeList, ref tipTakeStartIndex, ref isTipCountEnough);

            // 判断枪头是否足够，并提示
            if (!isTipCountEnough)
            {
                // 先复位
                CmdHelper.InitMachineAndEasy2Put(true, false);
                Dispatcher.Invoke(() =>
                {
                    // 需要置满的枪头盘位
                    var tipTemplateIndexNeedFillList = allTipTemplateIndexList.Select(p => p + 1).ToList();
                    var tipTemplateIndexNeedFillStr = String.Join("，", tipTemplateIndexNeedFillList);
                    // 提示枪头盘位置满枪头盒
                    if (MessageBox.Show((string)this.FindResource("Template") + " " + tipTemplateIndexNeedFillStr + " " + (string)this.FindResource("Prompt_Tip_Not_Enough_Pls_Fill_And_Continue"),
                            (string)this.FindResource("Prompt"), MessageBoxButton.OK, MessageBoxImage.Warning) ==
                        MessageBoxResult.OK)
                    {
                        foreach (var tipTemplate in allTipTemplateList)
                        {
                            // 如果设置的开始位置与原来的一样，,必须先设为-1，再设置
                            if (tipTemplate.SplitButtonTipsBoxPos.SelectedIndex == 0)
                            {
                                tipTemplate.SplitButtonTipsBoxPos.SelectedIndex = -1;
                                tipTemplate.SplitButtonTipsBoxPos.SelectedIndex = 0;
                            }
                            else
                                tipTemplate.SplitButtonTipsBoxPos.SelectedIndex = 0;
                        }

                        // 重新计算取枪头信息
                        nextTipIndex = TipHelper.CalcTipPos(headUsedIndex, consumableType, tipChannel2DArray, allTipTemplateList, ref tipTemplateUsedIndex, ref tipUsedIndexThisTimeList, ref tipTakeStartIndex, ref isTipCountEnough);
                    }
                });
            }

            // 取枪头
            CmdHelper.TakeTipInfo.TipUsedIndexList = tipUsedIndexThisTimeList;
            CmdHelper.TakeTip(headUsedIndex, consumableType, consumableTypeNext, tipTemplateUsedIndex, tipTakeStartIndex);

            // 枪头盒灵活取枪头
            var tipTemplateUsed = tipTemplateDict[tipTemplateUsedIndex];
            // 多通道移液头间距与枪头盒孔距比例
            var multiChannelStepAndTipBoxStepRelation = TipHelper.MultiChannelStepAndConsumableStepRelation(headUsedIndex, tipChannel2DArray, consumableType);
            // 枪头盒灵活取枪头 或者 多通道移液头间距与枪头盒孔距比例不一致
            if (tipTemplateUsed.TipBoxFlexible || multiChannelStepAndTipBoxStepRelation != 1.0m)
            {
                foreach (var rowCol in tipUsedIndexThisTimeList)
                {
                    tipTemplateUsed.TipBoxUsedStatus2DArray[rowCol.Row, rowCol.Col] = true;
                }
                Dispatcher.Invoke(() =>
                {
                    tipTemplateUsed.RefreshTemplateHolesColor();
                });
            }
            else
            {
                // 更新上一个孔颜色和下一个孔位置（直接更改SelectedIndex就可以）
                Dispatcher.Invoke(() =>
                {
                    if (nextTipIndex < 0)
                    {
                        tipTemplateUsed.SplitButtonTipsBoxPos.SelectedIndex = nextTipIndex;
                    }
                    else
                    {
                        // 把nextTipIndex转为孔名称（如A1、B2等），避免枪头盒下拉列表总数和nextTipIndex不是对应关系造成的取枪头定位问题
                        var posStr = ConsumableHelper.GetHolePosStr(nextTipIndex, consumableType.RowCount, consumableType.ColCount, ParamsHelper.CommonSettingList[headUsedIndex].A1Pos, false);
                        tipTemplateUsed.SplitButtonTipsBoxPos.SelectedItem = posStr;
                        // tipTemplateUsed.SplitButtonTipsBoxPos.SelectedIndex = nextTipIndex;
                    }
                });
            }
        }

        /// <summary>
        /// 退枪头
        /// </summary>
        /// <param name="headUsedIndex">使用的移液头Index</param>
        /// <param name="isNeedZ0AfterRelease">退枪头后是否需要高度复位</param>
        /// <param name="isMidway">是否中途退枪头</param>
        /// <param name="releaseTipPosIndex">退枪头位置Index</param>
        /// <param name="isNeedManualStop"></param>
        private void ActionReleaseTip(int headUsedIndex, bool isNeedZ0AfterRelease, bool isMidway, int releaseTipPosIndex, bool isNeedManualStop)
        {
            CmdHelper.ReleaseTip(headUsedIndex, isNeedZ0AfterRelease, isMidway, releaseTipPosIndex, isNeedManualStop);

            // TODO 如果枪头退回到取枪头位置，就把取枪头位置自动置满，可参考凌恩25盘位做法
            // Dispatcher.Invoke(() =>
            // {
            //     if (releaseTip2Origin)
            //     {
            //         var tipTemplateUsed = tipTemplateDict[CmdHelper.TakeTipInfo.TemplateIndex];
            //         // 全部枪头置满
            //         if (CmdHelper.TakeTipInfo.TipUsedIndexList.Count == tipTemplateUsed.TipBoxUsedStatus2DArray.Length)
            //         {
            //             Dispatcher.Invoke(() =>
            //             {
            //                 tipTemplateUsed.SplitButtonTipsBoxPos.SelectedIndex = 0;
            //             });
            //         }
            //         // 部分枪头置满
            //         else
            //         {
            //             foreach (var rowCol in CmdHelper.TakeTipInfo.TipUsedIndexList)
            //             {
            //                 tipTemplateUsed.TipBoxUsedStatus2DArray[rowCol.Row, rowCol.Col] = false;
            //             }
            //             Dispatcher.Invoke(() =>
            //             {
            //                 tipTemplateUsed.RefreshTemplateHolesColor();
            //             });
            //         }
            //     }
            // });
        }

        /// <summary>
        /// 解析特殊指令
        /// </summary>
        /// <param name="cmd"></param>
        /// <param name="isTxtLink">是否文件链接</param>
        public void ParseCmdLine(string cmd, bool isTxtLink)
        {
            // 拆分行
            string[] lineCmd = cmd.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lineCmd)
            {
                // 剔除相关特殊指令
                if (isTxtLink && ObjectUtils.CheckCmdExist(line))
                    continue;

                // 拆分分号
                string[] semiCmd = line.Split(new[] { ';', '；' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var semi in semiCmd)
                {
                    // 剔除相关特殊指令
                    if (!isTxtLink && ObjectUtils.CheckCmdExist(semi))
                        continue;

                    // 等待指令
                    if (semi.ToLower().StartsWith("wait"))
                    {
                        // 剔除“WAIT”
                        var subCmd = semi.Substring(4).Trim();

                        // 一直暂停
                        if (subCmd.Equals(""))
                        {
                            Dispatcher.Invoke(() =>
                            {
                                // 马上停止下一个指令执行
                                CmdHelper.isManualPause = true;
                                CmdHelper.isManualStop = false;
                                // 模拟手动点击“暂停”
                                SetLoadingStatus(ERunStatus.Pause, false);
                            });
                        }
                        // 暂停，并弹出框提示
                        else if (subCmd.Contains("*"))
                        {
                            Dispatcher.Invoke(() =>
                            {
                                // 马上停止下一个指令执行
                                CmdHelper.isManualPause = true;
                                CmdHelper.isManualStop = false;
                                // 模拟手动点击“暂停”
                                SetLoadingStatus(ERunStatus.Pause, false);
                                this.LabelPrompt.Content = subCmd.Substring(1);
                            });
                        }
                        // 暂停x秒
                        else
                        {
                            var totalSec = Utils.DataHelper.GetTotalSeconds(subCmd);
                            ActionWait(totalSec, (string)this.FindResource("Wait"));
                        }
                    }
                    // 普通指令
                    else
                    {
                        // 检测试管摆放指令
                        if (semi.ToLower().Contains(AutoLiquid_Library.Utils.ConstantsUtils.CheckTubeCmd.ToLower()))
                        {
                            var otherCmd = semi.ToLower().Replace(AutoLiquid_Library.Utils.ConstantsUtils.CheckTubeCmd.ToLower(), "");
                            CheckTube();

                            CmdHelper.DoCmd(otherCmd.Trim(), true);
                        }
                        else
                            CmdHelper.DoCmd(semi.Trim(), true);
                    }
                }
            }
        }

        /// <summary>
        /// 检测试管摆放（如没摆放，就等待）
        /// </summary>
        private void CheckTube()
        {
            // 是否检测完成
            var isCheckSuccess = false;
            CmdHelper.frmDAE.IsTubeExist = false;
            // 检测次数
            var trueCheckCount = 3;
            // 连续为true的次数
            var trueContinuousCount = 0;

            /**
             * 判断逻辑：
             * ①快速检测：快速检测10次（检测间隔为20ms），不弹出提示框，如果连续3次true，则继续后面的步骤； 如果false，跳到②普通检测
             * ②普通检测：弹出提示屏幕，检测3次（检测间隔为500ms）
             */
            // 快速检测
            for (var i = 0; i < 10; i++)
            {
                // 发送检测指令
                CmdHelper.CheckTubeExist(false);
                Thread.Sleep(20);
                CmdHelper.ManualStop(false);

                if (CmdHelper.frmDAE.IsTubeExist)
                {
                    trueContinuousCount++;
                    if (trueContinuousCount >= trueCheckCount)
                    {
                        isCheckSuccess = true;
                        break;
                    }
                }
                else
                    trueContinuousCount = 0; // 只要有1次不为true，就复位
            }

            // 普通检测
            if (!isCheckSuccess)
            {
                trueContinuousCount = 0;

                // 弹出框提示
                WindowMessageBox wmb = null;
                Dispatcher.Invoke(() =>
                {
                    wmb = new WindowMessageBox();
                    wmb.Show();
                });

                while (trueContinuousCount < trueCheckCount)
                {
                    // 发送检测指令
                    CmdHelper.CheckTubeExist(false);
                    Thread.Sleep(500);
                    CmdHelper.ManualStop(false);

                    if (CmdHelper.frmDAE.IsTubeExist)
                        trueContinuousCount++;
                    else
                        trueContinuousCount = 0; // 只要有1次不为true，就复位
                }

                Dispatcher.Invoke(() =>
                {
                    wmb?.Close();
                });
            }

            // 复位属性
            CmdHelper.frmDAE.IsTubeExist = false;
        }

        /// <summary>
        /// 时间等待
        /// </summary>
        /// <param name="waitSec">时间</param>
        /// <param name="title">显示标题</param>
        private void ActionWait(int waitSec, string title)
        {
            LogHelper.Info(title, waitSec + (string)this.FindResource("Second"));
            Dispatcher.Invoke(() =>
            {
                SetLoadingStatus(ERunStatus.Countdown, false);

                this.LabelIntervalRemainTitle.Content = title + (string)this.FindResource("IntervalRemain");
                this.LabelIntervalRemain.Content = waitSec;

                this.StackPanelIntervalRemain.Visibility = Visibility.Visible;
            });
            // 已经过去的时间
            var waitTimePassed = 0;
            while (waitTimePassed < waitSec)
            {
                Thread.Sleep(1000);
                waitTimePassed += 1;

                Dispatcher.Invoke(() =>
                {
                    var waitRemain = waitSec - waitTimePassed;
                    this.LabelIntervalRemain.Content = waitRemain;
                });
                CmdHelper.ManualStop(false);
            }

            Dispatcher.Invoke(() =>
            {
                this.StackPanelIntervalRemain.Visibility = Visibility.Collapsed;
                SetLoadingStatus(ERunStatus.Running, false);
            });
        }

        /// <summary>
        /// 保存主界面截图到 Documents\<ProcessesName>\Records\<yyyy-MM-dd>\
        /// 文件名：{excelBaseName}_截图_{timestamp}.png
        /// </summary>
        private void SaveMainWindowScreenshot()
        {
            try
            {
                var excelBase = string.IsNullOrWhiteSpace(this.excelFilesNameImported)
                    ? "UnknownExcel"
                    : Path.GetFileNameWithoutExtension(this.excelFilesNameImported);

                var recordsDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    (string)Application.Current.FindResource("ProcessesName"),
                    "Records",
                    DateTime.Now.ToString("yyyy-MM-dd"));

                Directory.CreateDirectory(recordsDir);

                var timestamp = DateTime.Now.ToString("yyyyMMddHHmmssfff");
                var fileName = $"{excelBase}_截图_{timestamp}.png";
                var fullPath = Path.Combine(recordsDir, fileName);

                // 截图需在 UI 线程执行 Rendering
                this.Dispatcher.Invoke(() =>
                {
                    try
                    {
                        // 获取窗口的可呈现大小（包括窗口客户区）
                        var width = (int)Math.Max(1, this.ActualWidth);
                        var height = (int)Math.Max(1, this.ActualHeight);

                        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                        // Render the window (this) visual. 若窗口中存在 Popup/TopMost 元素，它们可能不会被包含。
                        rtb.Render(this);

                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(rtb));

                        using (var fs = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
                        {
                            encoder.Save(fs);
                        }
                    }
                    catch (Exception exInner)
                    {
                        LogHelper.Error("SaveMainWindowScreenshot render/save error: " + exInner.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                LogHelper.Error("SaveMainWindowScreenshot error: " + ex.Message);
            }
        }

        /// <summary>
        /// 在 Run 开始时调用：根据 ParamsHelper.IO 启动摄像/录像
        /// 把此方法呼叫放在 RunProcedure 开始处（或 Run 开始的合适位置）
        /// </summary>
        public void StartCaptureForRun()
        {
            try
            {
                var excelName = string.IsNullOrWhiteSpace(this.excelFilesNameImported)
                    ? "UnknownExcel"
                    : Path.GetFileNameWithoutExtension(this.excelFilesNameImported);

                // 1) 先保存主界面截图（同步完成）
                SaveMainWindowScreenshot();

                // 2) 异步启动，避免阻塞 UI 线程
                Task.Run(() =>
                {
                    CameraUtils.Start(excelName, ParamsHelper.IO.ScanPhotoMode, ParamsHelper.IO.TakePhotoDelayMid);
                });
            }
            catch (Exception ex)
            {
                LogHelper.Error("StartCaptureForRun error: " + ex.Message);
            }
        }

        /// <summary>
        /// 在 Run 结束时调用：停止摄像或触发拍 end 照
        /// 把此方法呼叫放在 Run 结束（或 Run 被中断/停止）的合适位置
        /// </summary>
        public void StopCaptureForRun()
        {
            try
            {
                Task.Run(() =>
                {
                    CameraUtils.Stop();
                });
            }
            catch (Exception ex)
            {
                LogHelper.Error("StopCaptureForRun error: " + ex.Message);
            }
        }
    }
}
