using CSUtilities.Text;
using System.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ACadSharp.Classes;
using ACadSharp.Entities;
using ACadSharp.Tables;

namespace ACadSharp.IO
{
	/// <summary>
	/// Base class for the CAD writers.
	/// </summary>
	public abstract class CadWriterBase<T> : ICadWriter
		where T : CadWriterConfiguration, new()
	{
		/// <inheritdoc/>
		public event NotificationEventHandler OnNotification;

		/// <summary>
		/// Configuration for the writer.
		/// </summary>
		public T Configuration { get; set; } = new T();

		protected CadDocument _document;

		protected Encoding _encoding;

		protected Stream _stream;

		protected CadWriterBase(Stream stream, CadDocument document)
		{
			this._stream = stream;
			this._document = document;
		}

		/// <inheritdoc/>
		public abstract void Dispose();

		/// <inheritdoc/>
		public virtual void Write()
		{
			this._document.UpdateImageReactors();

			if (this.Configuration.PreserveClassNumbers)
			{
				this.updateDxfClassesPreservingClassNumbers();
			}
			else
			{
				this._document.UpdateDxfClasses(this.Configuration.ResetDxfClasses);
			}

			if (this.Configuration.UpdateDimensionsInModel)
			{
				this.updateDimensions(this._document.ModelSpace);
			}

			if (this.Configuration.UpdateDimensionsInBlocks)
			{
				foreach (var item in this._document.BlockRecords)
				{
					if (item.Name.Equals(BlockRecord.ModelSpaceName, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					this.updateDimensions(item);
				}
			}

			this._encoding = this.getListedEncoding(this._document.Header.CodePage);
		}

		/// <summary>
		/// CadAgent 补丁（非上游代码）：保留源类号地更新 DXF 类——实例计数照常更新，
		/// 但类号不被 <see cref="DxfClassCollection.ResetClassNumbers"/> 按插入顺序重排。
		/// 新增类若与保留类号冲突 → 抛异常 fail-closed（写侧中止，不产出非法类表）。
		/// </summary>
		private void updateDxfClassesPreservingClassNumbers()
		{
			var sourceNumbers = new Dictionary<string, short>(StringComparer.OrdinalIgnoreCase);
			foreach (DxfClass item in this._document.Classes)
			{
				sourceNumbers[item.DxfName] = item.ClassNumber;
			}

			this._document.UpdateDxfClasses(this.Configuration.ResetDxfClasses);

			foreach (DxfClass item in this._document.Classes)
			{
				if (sourceNumbers.TryGetValue(item.DxfName, out short number))
				{
					item.ClassNumber = number;
				}
			}

			var seen = new Dictionary<short, string>();
			foreach (DxfClass item in this._document.Classes)
			{
				if (seen.TryGetValue(item.ClassNumber, out string? other))
				{
					throw new InvalidOperationException(
						$"PreserveClassNumbers: 类号冲突 {item.ClassNumber}（{other} 与 {item.DxfName}），拒绝写出非法类表");
				}

				seen[item.ClassNumber] = item.DxfName;
			}
		}

		protected Encoding getListedEncoding(string codePage)
		{
			CodePage code = CadUtils.GetCodePage(codePage);

			try
			{
#if !NET48
				Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
#endif
				return Encoding.GetEncoding((int)code);
			}
			catch (Exception ex)
			{
				this.triggerNotification($"Encoding with code {code} not found, using Windows-1252 as default", NotificationType.Warning, ex);
			}

			return TextEncoding.Windows1252();
		}

		protected void triggerNotification(string message, NotificationType notificationType, Exception ex = null)
		{
			this.triggerNotification(this, new NotificationEventArgs(message, notificationType, ex));
		}

		protected void triggerNotification(object sender, NotificationEventArgs e)
		{
			this.OnNotification?.Invoke(sender, e);
		}

		private void updateDimensions(BlockRecord record)
		{
			foreach (var item in record.Entities.OfType<Dimension>())
			{
				item.UpdateBlock();
			}
		}
	}
}