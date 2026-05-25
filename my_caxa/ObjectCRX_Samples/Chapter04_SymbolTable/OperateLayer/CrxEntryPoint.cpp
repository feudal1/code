// OperateLayerEntryPoint.cpp : COperateLayerEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "dbapserv.h"
#include "dbsymtb.h"
#include "crxutcds.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXNewLayer()
{
	// 提示用户输入新建图层的名称
	CxCHAR layerName[100];
	if (crxedGetString(CAXA::kFalse, _T("\n输入新图层的名称："),layerName) != RTNORM)
	{
		return;
	}
	// 获得当前图形的层表
	CRxDbLayerTable *pLayerTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getLayerTable(pLayerTbl, CRxDb::kForWrite);
	// 是否已经包含指定的层表记录
	if (pLayerTbl->has(layerName))
	{
		pLayerTbl->close();
		return;
	}
	// 创建新的层表记录
	CRxDbLayerTableRecord *pLayerTblRcd;
	pLayerTblRcd = new CRxDbLayerTableRecord();
	pLayerTblRcd->setName(layerName);
	// 将新建的层表记录添加到层表中
	CRxDbObjectId layerTblRcdId;
	pLayerTbl->add(layerTblRcdId, pLayerTblRcd);
	crxdbHostApplicationServices()->workingDatabase()
		->setClayer(layerTblRcdId);
	pLayerTblRcd->close();
	pLayerTbl->close();
}

void CRXLayerColor()
{
	// 提示用户输入要修改的图层名称
	CxCHAR layerName[100];
	if (crxedGetString(CAXA::kFalse, _T("\n输入图层的名称："),layerName) != RTNORM)
	{
		return;
	}
	// 获得当前图形的层表147
	CRxDbLayerTable *pLayerTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getLayerTable(pLayerTbl, CRxDb::kForRead);
	// 判断是否包含指定名称的层表记录
	if (!pLayerTbl->has(layerName))
	{
		pLayerTbl->close();
		return;
	}
	// 获得指定层表记录的指针
	CRxDbLayerTableRecord *pLayerTblRcd;
	pLayerTbl->getAt(layerName, pLayerTblRcd, CRxDb::kForWrite);
	// 弹出“颜色”对话框
	CRxCmColor oldColor = pLayerTblRcd->color();
	int nCurColor = oldColor.colorIndex(); // 图层修改前的颜色
	int nNewColor = 135; // 用户设置的颜色
	oldColor.setColorIndex(nNewColor);

	pLayerTblRcd->setColor(oldColor);
	pLayerTblRcd->close();
	pLayerTbl->close();
}

//删除指定图层
void CRXDelLayer()
{
	// 提示用户输入要修改的图层名称
	CxCHAR layerName[100];
	if (crxedGetString(CAXA::kFalse,_T("\n输入图层的名称："),layerName) != RTNORM)
	{
		return;
	}
	// 获得当前图形的层表
	AcDbLayerTable *pLayerTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getLayerTable(pLayerTbl, CRxDb::kForRead);
	// 判断是否包含指定名称的层表记录
	if (!pLayerTbl->has(layerName))
	{
		pLayerTbl->close();
		return;
	}
	// 获得指定层表记录的指针
	CRxDbLayerTableRecord *pLayerTblRcd;
	pLayerTbl->getAt(layerName, pLayerTblRcd, CRxDb::kForWrite);
	pLayerTblRcd->erase(); // 为其设置“删除”标记
	pLayerTblRcd->close();
	pLayerTbl->close();
}

void CRXExportLayer()
{
	// 创建所要导出的文本文件
	CStdioFile f;
	CFileException e;
	CxCHAR *pFileName = _T("C:\\layers.txt");
	if (!f.Open(pFileName, CFile::modeCreate | CFile::modeWrite, &e))
	{
		crxutPrintf(_T("\n创建导出文件失败！"));
		return;
	}
	// 获得层表指针
	CRxDbLayerTable *pLayerTbl;
	CRxDbLayerTableRecord *pLayerTblRcd;
	crxdbHostApplicationServices()->workingDatabase()
		->getLayerTable(pLayerTbl, CRxDb::kForRead);
	// 使用遍历器访问每一条层表记录
	CRxDbLayerTableIterator *pItr;
	pLayerTbl->newIterator(pItr);
	for (; !pItr->done(); pItr->step())
	{
		pItr->getRecord(pLayerTblRcd, CRxDb::kForRead);
		//输出图层的信息
		CString strLayerInfo; // 图层名称
		CxCHAR *layerName;
		pLayerTblRcd->getName(layerName);
		strLayerInfo = layerName;
		free(layerName);
		strLayerInfo += ","; // 分隔符
		CString strColor; // 图层颜色
		CRxCmColor color = pLayerTblRcd->color();
		strColor.Format(_T("%d"), color.colorIndex());
		strLayerInfo += strColor;

		strLayerInfo += ",";
		CString strLinetype; // 图层线型
		CRxDbLinetypeTableRecord *pLinetypeTblRcd;
		crxdbOpenObject(pLinetypeTblRcd,
			pLayerTblRcd->linetypeObjectId(),
			CRxDb::kForRead);
		CxCHAR *linetypeName;
		pLinetypeTblRcd->getName(linetypeName);
		pLinetypeTblRcd->close();
		strLinetype = linetypeName;
		free(linetypeName);
		strLayerInfo += strLinetype;
		strLayerInfo += ",";
		CString strLineWeight; // 图层的线宽

		CRxDb::LineWeight lineWeight = pLayerTblRcd->lineWeight();
		strLineWeight.Format(_T("%d"), lineWeight);
		strLayerInfo += strLineWeight;
		//将图层特性写入到文件中
		f.WriteString(strLayerInfo);
		f.WriteString(_T("\n"));
		pLayerTblRcd->close();
	}
	delete pItr;
	pLayerTbl->close();
}
BOOL GetFieldText(CString strLineText, CStringArray &fields)
{
	if (strLineText.Find(_T(","), 0) == -1) // 如果找不到英文逗号，函数退出
	{
		return FALSE;
	}
	int nLeftPos = 0, nRightPos = 0; // 查找分隔符的起始位置
	while ((nRightPos = strLineText.Find(_T(","), nRightPos)) != -1)
	{
		fields.Add(strLineText.Mid(nLeftPos, nRightPos - nLeftPos));
		nLeftPos = nRightPos + 1;
		nRightPos++;
	}
	// 最后一个列的数据
	fields.Add(strLineText.Mid(nLeftPos));
	return TRUE;
}


void CRXImportLayer()
{
	CStdioFile f;
	CFileException e;
	CxCHAR *pFileName = _T("C:\\layers.txt");
	if (!f.Open(pFileName, CFile::modeRead, &e))
	{
		crxutPrintf(_T("\n打开导入文件失败！"));
		return;
	}
	// 获得层表指针
	CRxDbLayerTable *pLayerTbl;
	crxdbHostApplicationServices()->workingDatabase()
		->getLayerTable(pLayerTbl, CRxDb::kForWrite);
	// 读取文件中的每一行数据
	CString strLineText; // 一行文字
	while (f.ReadString(strLineText))
	{
		// 跳过空行
		if (strLineText.IsEmpty())
			continue;
		// 解析出图层名称、颜色、线型和线宽
		CStringArray layerInfos;
		if (!GetFieldText(strLineText, layerInfos))
			continue;
		// 创建新的层表记录，或者打开存在的块表记录
		CRxDbLayerTableRecord *pLayerTblRcd;
		CRxDbObjectId layerTblRcdId;
		if (pLayerTbl->has(layerInfos.GetAt(0)))
		{
			pLayerTbl->getAt(layerInfos.GetAt(0), layerTblRcdId);
		}

		else
		{
			pLayerTblRcd = new CRxDbLayerTableRecord();
			pLayerTblRcd->setName(layerInfos.GetAt(0));
			pLayerTbl->add(layerTblRcdId, pLayerTblRcd);
			pLayerTblRcd->close();
		}
		crxdbOpenObject(pLayerTblRcd, layerTblRcdId,CRxDb::kForWrite);
		// 设置层表记录的颜色
		CRxCmColor color;
		CAXA::UInt16 colorIndex = _ttoi(layerInfos.GetAt(1));
		color.setColorIndex(colorIndex);
		pLayerTblRcd->setColor(color);
		// 设置线型
		CRxDbLinetypeTable *pLinetypeTbl;
		CRxDbObjectId linetypeId;
		crxdbHostApplicationServices()->workingDatabase()
			->getLinetypeTable(pLinetypeTbl, CRxDb::kForRead);
		if (pLinetypeTbl->has(layerInfos.GetAt(2)))
		{
			pLinetypeTbl->getAt(layerInfos.GetAt(2), linetypeId);
		}
		else
		{
			pLinetypeTbl->getAt(_T("Continous"), linetypeId);
		}
		pLayerTblRcd->setLinetypeObjectId(linetypeId);
		pLinetypeTbl->close();
		// 设置线宽
		CRxDb::LineWeight lineWeight =(CRxDb::LineWeight)_ttol(layerInfos.GetAt(3));
		pLayerTblRcd->setLineWeight(lineWeight);

		pLayerTblRcd->close();
	}
	pLayerTbl->close();
}


//-----------------------------------------------------------------------------
//----- COperateLayerEntryPoint
class COperateLayerApp:public AcRxArxApp
{
public:
	COperateLayerApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		crxedRegCmds->addCommand(_T("NewLayer"),_T("GNewLayer "),_T("LNewLayer"),ACRX_CMD_MODAL,&CRXNewLayer);
		crxedRegCmds->addCommand(_T("LayerColor"),_T("GLayerColor"),_T("LLayerColor"),ACRX_CMD_MODAL,&CRXLayerColor);
		crxedRegCmds->addCommand(_T("DelLayer"),_T("GDelLayer"),_T("LDelLayer"),ACRX_CMD_MODAL,&CRXDelLayer);
		crxedRegCmds->addCommand(_T("ExportLayer"),_T("GExportLayer"),_T("LExportLayer"),ACRX_CMD_MODAL,&CRXExportLayer);
		crxedRegCmds->addCommand(_T("ImportLayer"),_T("GImportLayer"),_T("LImportLayer"),ACRX_CMD_MODAL,&CRXImportLayer);
		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		crxedRegCmds->removeGroup(_T("NewLayer "));
		crxedRegCmds->removeGroup(_T("LayerColor"));
		crxedRegCmds->removeGroup(_T("DelLayer"));
		crxedRegCmds->removeGroup(_T("ExportLayer"));
		crxedRegCmds->removeGroup(_T("ImportLayer"));
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(COperateLayerApp)