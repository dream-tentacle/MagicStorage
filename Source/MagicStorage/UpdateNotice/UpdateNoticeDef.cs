using System.Collections.Generic;
using Verse;

namespace MagicStorage
{
	public class UpdateNoticeSection
	{
		public string heading;
		public List<string> entries = new List<string>();
	}

	/// <summary>
	/// 每个版本一条日志。在同目录的 UpdateNotices.json 中维护双语内容、分类和颜色。
	/// 编译或部署时从 JSON 生成 Defs 和中文 DefInjected，保留既有的 Def 名和翻译键。
	/// - version：本条日志对应的 Mod 版本号，与 About.xml 的 modVersion 比较。
	/// - entries：正文，每条单独一段；可用 DefInjected 翻译
	///   （&lt;defName.entries.0&gt;正文&lt;/defName.entries.0&gt;）。
	/// - label：日志窗口的标题词条（本 Mod 里各条都写同一个词条，即「更新日志」）。
	/// 注意：原版解析 Def 的 XML 元素名用的是完整类型名（含命名空间），
	/// 所以 XML 里必须写成 &lt;MagicStorage.UpdateNoticeDef&gt;，
	/// DefInjected 的文件夹名也必须是 MagicStorage.UpdateNoticeDef。
	/// </summary>
	public class UpdateNoticeDef : Def
	{
		/// <summary>本条日志对应的 Mod 版本号（如 "1.0.2"）。</summary>
		public string version;

		/// <summary>日志正文，每条一段。</summary>
		public List<string> entries = new List<string>();

		/// <summary>可选的分组正文。填写后优先按小标题分组显示；entries 继续兼容旧日志。</summary>
		public List<UpdateNoticeSection> sections = new List<UpdateNoticeSection>();

		public override IEnumerable<string> ConfigErrors()
		{
			foreach (string error in base.ConfigErrors())
			{
				yield return error;
			}

			if (version.NullOrEmpty())
			{
				yield return "version is null or empty (should match the modVersion in About.xml).";
			}

			if (entries.NullOrEmpty() && sections.NullOrEmpty())
			{
				yield return "both entries and sections are null or empty.";
			}

			for (int i = 0; i < (sections?.Count ?? 0); i++)
			{
				UpdateNoticeSection section = sections[i];
				if (section == null)
				{
					yield return "sections[" + i + "] is null.";
					continue;
				}
				if (section.heading.NullOrEmpty())
				{
					yield return "sections[" + i + "].heading is null or empty.";
				}
				if (section.entries.NullOrEmpty())
				{
					yield return "sections[" + i + "].entries is null or empty.";
				}
			}
		}
	}
}
