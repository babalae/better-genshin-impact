using CommunityToolkit.Mvvm.ComponentModel;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.I18n;
using System;
using System.ComponentModel;

namespace BetterGenshinImpact.Model
{
    public partial class StatusItem : ObservableObject
    {
        public string Name { get; }
        public string LocalizedName => I18nService.Instance.Translate(Name);

        /// <summary>取得现在生效的开关所在的一段设置；切换账号后是另一个对象</summary>
        private readonly Func<object> _source;
        private string _propertyName { get; set; }

        [ObservableProperty] private bool _isEnabled;

        /// <summary>
        /// 显示一项实时任务是否启用
        /// </summary>
        /// <param name="name">带图标的名称</param>
        /// <param name="config">配置根</param>
        /// <param name="section">取得开关所在的一段设置</param>
        /// <param name="propertyName">开关的属性名</param>
        public StatusItem(string name, AllConfig config, Func<AccountConfig, INotifyPropertyChanged> section, string propertyName = "Enabled")
        {
            Name = name;
            _source = () => section(config.Account);
            _propertyName = propertyName;

            config.ObserveAccount(section, OnSourcePropertyChanged);
            PropertyChangedEventManager.AddHandler(I18nService.Instance, OnI18nPropertyChanged, nameof(I18nService.Revision));
            IsEnabled = GetSourceValue();
        }

        private void OnI18nPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(I18nService.Revision))
            {
                OnPropertyChanged(nameof(LocalizedName));
            }
        }

        private bool GetSourceValue()
        {
            var source = _source();
            var property = source.GetType().GetProperty(_propertyName);
            ArgumentNullException.ThrowIfNull(property);
            var value = property.GetValue(source);
            ArgumentNullException.ThrowIfNull(value);
            return (bool)value;
        }


        private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == _propertyName)
            {
                this.IsEnabled = GetSourceValue();
            }
        }
    }
}
