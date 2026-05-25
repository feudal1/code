// TestCrxProjectEntryPoint.cpp : CTestCrxProjectEntryPoint 

#include "stdafx.h"
#include "resource.h"
#include "crxDefine.h"
#include "crxutcds.h"
#include "dbmain.h"
#include "crxdocman.h"
#include "dbsymtb.h"
#include "dbapserv.h"
#include "cdscodes.h"
#include "crxedcds.h"
#include "dbbomsymtb.h"
 
//-----------------------------------------------------------------------------
#define szRDS _RXST("")


void SetPaperScale()
{
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();
	CDraft::ErrorStatus es = CDraft::eOk;
	CRxDbPaperTable* pTable;
	es = pDb->getPaperTable(pTable,CRxDb::kForRead);
	if (es != CDraft::eOk)
		return ;
	CRxDbPaperTableRecord* pRecord;
	pTable->getAt(_T("Model"),pRecord,CRxDb::kForWrite);
	if (pRecord != NULL)
	{
		pRecord->setPaperScale(5.0);
		pRecord->close();
	}
	pTable->close();
}


void GetBomInfo()
{
	// 获得得当前图形数据库
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();

	// 打开当前图形模型空间块表记录
	CDraft::ErrorStatus es = CDraft::eOk;
	//
	CRxDbPaperTable* pTable;
	es = pDb->getPaperTable(pTable, CRxDb::kForRead);
	if (es != CDraft::eOk)
		return ;
	CRxDbPaperTableRecord* pRecord;

	pTable->getAt(_T("Model"),pRecord,CRxDb::kForRead);
	//如果记录不为空，则读取明细表内容
	if (pRecord != NULL)
	{
		//pRecord->SetTemplateFile()
		CString strHeader,strItem,strContent,strBom;
		strHeader = _T("\n");
		CRxTableInfoObject* pBomInfo(NULL);
		pRecord->getBomInfo(&pBomInfo);
        int iCol =  pBomInfo->getColCount();
		int iRow = pBomInfo->getRowCount();
		for (int j=0;j<iRow;j++)
		{
			for (int i=0;i<iCol;i++)
			{
				if (j == 0)
				{
					CxCHAR* cHeader;
					pBomInfo->getBomHeaderAt(i,cHeader);
					strItem = cHeader;
					strHeader = strHeader + strItem  + _T("；");
				}
				CxCHAR* cItem;
				pBomInfo->getBomItemAt(j,i,cItem);
				strItem = cItem;
				strContent = strContent + strItem + _T("；");
			}
			strContent += _T("\n");
		}
		strBom = strHeader + _T("\n") + strContent;
		crxutPrintf(strBom);
		pRecord->ReleaseTableInfoObject(pBomInfo);
	}
	else
	{
		acutPrintf(_T("error"));
	}
}

void SetBomInfo()
{
	// 获得得当前图形数据库
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();
	// 打开当前图形模型空间块表记录
	CDraft::ErrorStatus es = CDraft::eOk;
	CRxDbPaperTable* pTable;
	es = pDb->getPaperTable(pTable,CRxDb::kForRead);
	if (es != CDraft::eOk)
		return ;
	CRxDbPaperTableRecord* pRecord;
	pTable->getAt(_T("Model"),pRecord,CRxDb::kForRead);
	if (pRecord != NULL)
	{
		CString strHeader,strItem,strContent,strBom;
		strHeader = _T("\n");
		CRxTableInfoObject* pBomInfo(NULL);
		pRecord->getBomInfo(&pBomInfo);
		int iCol =  pBomInfo->getColCount();
		int iRow = pBomInfo->getRowCount();

		for (int j=1;j<iCol;j++)
		{
			pBomInfo->setBomItemAt(iRow-1,j,_T("Test"));
		}
		pRecord->setBomInfo(pBomInfo);
		pRecord->ReleaseTableInfoObject(pBomInfo);
	}
}

void SetTitleValue()
{
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();
	CDraft::ErrorStatus es = CDraft::eOk;
	CRxDbPaperTable* pTable;

	es = pDb->getPaperTable(pTable,CRxDb::kForRead);
	if (es != CDraft::eOk)
		return ;
	CRxDbPaperTableRecord* pRecord;
	pTable->getAt(_T("Model"),pRecord,CRxDb::kForRead);
	if (pRecord != NULL)
	{
		CString strAttName;
		
		CRxAttCollInfoObject* pTitleInfo(NULL);
		pRecord->getTitleInfo(&pTitleInfo);
		int iCount = pTitleInfo->getAttributesCount();
		for (int i=0;i<iCount;i++)
		{
			CxCHAR* cAttName;
			pTitleInfo->getAttributeName(cAttName,i);
			strAttName = cAttName;
			if (strAttName.Compare(_T("图纸编号")) == 0)
			{
				//设置图纸编号
				pTitleInfo->setAttributeValue(_T("测试XX"),i);
				break;
			}
		}
		for (int i=0;i<iCount;i++)
		{
			CxCHAR* cAttName;
			CxCHAR* cAttValue;
			pTitleInfo->getAttributeName(cAttName,i);
			pTitleInfo->getAttributeValue(cAttValue,cAttName);
		}
		es = pRecord->setTitleInfo(pTitleInfo);
		if (es == CDraft::eOk)
		{
			//设置成功
			crxutPrintf(_T("Has Set Title"));
		}
		pRecord->ReleaseAttCollInfoObject(pTitleInfo);
	}
}

void SetTitleValue1()
{
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();
	CDraft::ErrorStatus es = CDraft::eOk;
	CRxDbPaperTable* pTable;

	es = pDb->getPaperTable(pTable,CRxDb::kForRead);
	if (es != CDraft::eOk)
		return ;
	CRxDbPaperTableRecord* pRecord;
	pTable->getAt(_T("Model"),pRecord,CRxDb::kForRead);
	if (pRecord != NULL)
	{
		//提示用户输入图纸编号
		CxCHAR tcTilte[40];
		if (crxedGetString(CAXA::kFalse, _T("\n请输入图纸标号："), tcTilte)==RTNORM)
		{
			CString strAttName;

			CRxAttCollInfoObject* pTitleInfo(NULL);
			pRecord->getTitleInfo(&pTitleInfo);
			int iCount = pTitleInfo->getAttributesCount();
			for (int i=0;i<iCount;i++)
			{
				CxCHAR* cAttName;
				pTitleInfo->getAttributeName(cAttName,i);
				strAttName = cAttName;
				if (strAttName.Compare(_T("图纸编号")) == 0)
				{
					//设置图纸编号
					pTitleInfo->setAttributeValue(tcTilte,i);
					break;
				}
			}
			
			es = pRecord->setTitleInfo(pTitleInfo);
			if (es == CDraft::eOk)
			{
				//设置成功
				crxutPrintf(_T("Has Set Title"));
			}
			pRecord->ReleaseAttCollInfoObject(pTitleInfo);
		}	
		
	}
}

//清理
void Purge()
{
	CRxDbObjectIdArray ObjectIdArray;
	CRxDbDatabase *pDb = crxdbHostApplicationServices()->workingDatabase();
	CRxDbLayerTable *pLayerTbl;//层管理器
	pDb->getLayerTable(pLayerTbl,CRxDb::kForWrite);
	ObjectIdArray.append(pLayerTbl->objectId());
	CRxDbLinetypeTable *pLnTypeTbl;//线形管理器
	pDb->getLinetypeTable(pLnTypeTbl,CRxDb::kForWrite);
	ObjectIdArray.append(pLnTypeTbl->objectId());
	CRxDbTextStyleTable *pTxtStyleTbl;//文本风格管理器
	pDb->getTextStyleTable(pTxtStyleTbl,CRxDb::kForWrite);
	ObjectIdArray.append(pTxtStyleTbl->objectId());
	CRxDbPartnoStyleTable *pPartnoStyle;//序号风格管理器
	pDb->getPartnoStyleTable(pPartnoStyle,CRxDb::kForWrite);
	ObjectIdArray.append(pPartnoStyle->objectId());
	pDb->purge(ObjectIdArray);
	pLayerTbl->close();
	pLnTypeTbl->close();
	pTxtStyleTbl->close();
	pPartnoStyle->close();
}



//-----------------------------------------------------------------------------
//----- CTestCrxProjectEntryPoint
class CTestCrxProjectApp:public AcRxArxApp
{
public:
	CTestCrxProjectApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here
		
	/*	crxedRegCmds->addCommand(_T("HelloApp"),_T("GAddLayer"),_T("AddLayer"),ACRX_CMD_MODAL,&createNewLayer);*/
		crxedRegCmds->addCommand(_T("HelloApp"),_T("SetScale"),_T("SetScale"),ACRX_CMD_MODAL,&SetPaperScale);
		crxedRegCmds->addCommand(_T("HelloApp"),_T("GetBom"),_T("GetBom"),ACRX_CMD_MODAL,&GetBomInfo);
		crxedRegCmds->addCommand(_T("HelloApp"),_T("SetBom"),_T("SetBom"),ACRX_CMD_MODAL,&SetBomInfo);
		crxedRegCmds->addCommand(_T("HelloApp"),_T("SetTitle"),_T("SetTitle"),ACRX_CMD_MODAL,&SetTitleValue);
		crxedRegCmds->addCommand(_T("HelloApp"),_T("test"),_T("test"),ACRX_CMD_MODAL,&SetTitleValue1);
		crxedRegCmds->addCommand(_T("HelloApp"),_T("PurgeDB"),_T("PurgeDB"),ACRX_CMD_MODAL,&Purge);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CTestCrxProjectApp)