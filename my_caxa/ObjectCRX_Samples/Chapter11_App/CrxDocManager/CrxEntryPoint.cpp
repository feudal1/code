// CrxDocManagerEntryPoint.cpp : CCrxDocManagerEntryPoint 

#include "stdafx.h"
#include "crxedcds.h"
#include "cdscodes.h"
#include "crxdocman.h"
#include "dbents.h"
#include "dbapserv.h"
#include "dbsymtb.h"



//-----------------------------------------------------------------------------
#define szRDS _RXST("")

void CRXCurDocCreateLine()
{
	// 获得起点和终点的坐标
	CRxGePoint3d ptStart(0, 0, 0);
	CRxGePoint3d ptEnd(150,100, 0);
	// 锁定文档
	crxDocManager->lockDocument(crxDocManager->mdiActiveDocument());

	CRxDbLine *pLine = new CRxDbLine(ptStart, ptEnd);
	CRxDbBlockTable *pBlockTable;
	crxDocManager->mdiActiveDocument()->database()
		->getBlockTable(pBlockTable, CRxDb::kForRead);
	CRxDbBlockTableRecord *pBlockTableRecord;
	pBlockTable->getAt(ACDB_MODEL_SPACE, pBlockTableRecord,
		CRxDb::kForWrite);
	CRxDbObjectId lineId;
	pBlockTableRecord->appendAcDbEntity(lineId, pLine);
	pBlockTable->close();
	pBlockTableRecord->close();
	pLine->close();

	// 解锁文档
	crxDocManager->unlockDocument(crxDocManager->mdiActiveDocument());
}

void CRXCurDocInformation()
{
	CRxApDocument* pActiveDoc  = crxDocManager->mdiActiveDocument();
	CString strfileName = pActiveDoc->fileName();
	CString strTile = pActiveDoc->docTitle();

	CString str;
	str.Format(_T("标题：%s 路径：%s"),strTile,strfileName);
	AfxMessageBox(str);
}

void CRXAllDocInfo()
{
	CRxApDocumentIterator* docIter = crxDocManager->newAcApDocumentIterator();
	while(!docIter->done())
	{
		CRxApDocument* doc  = docIter->document();
		if(doc)
		{
			CString strfileName = doc->fileName();
			CString strTile = doc->docTitle();

			CString str;
			str.Format(_T("标题：%s 路径：%s"),strTile,strfileName);
			AfxMessageBox(str);
		}
		docIter->step();
	}
}

void CRXNewDoc()
{
	crxDocManager->newDocument();
}

void CRXOpenDoc()
{
	crxDocManager->openDocument();
}

void CRXNewDocFile()
{
	CFileDialog dlgFile( TRUE, _T("tpl"), NULL,OFN_HIDEREADONLY|OFN_OVERWRITEPROMPT|OFN_EXPLORER, _T("TPL模板(*.tpl)|*.tpl|"));
	if(IDOK == dlgFile.DoModal())
	{
		crxDocManager->appContextNewDocument(dlgFile.GetPathName());
	}
}

void CRXOpenDocFile()
{
	CFileDialog dlgFile( TRUE, _T("exb"), NULL,OFN_HIDEREADONLY|OFN_OVERWRITEPROMPT|OFN_EXPLORER, _T("EXB文档(*.exb)|*.exb|"));
	if(IDOK == dlgFile.DoModal())
	{
		crxDocManager->appContextOpenDocument(dlgFile.GetPathName());
	}
}

void CRXCloseCurDoc()
{
	crxDocManager->closeDocument(crxDocManager->mdiActiveDocument());
}
//-----------------------------------------------------------------------------
//----- CCrxDocManagerEntryPoint
class CCrxDocManagerApp:public AcRxArxApp
{
public:
	CCrxDocManagerApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);

		// TODO: Add your initialization code here

		crxedRegCmds->addCommand(_T("DocManager"),_T("Gcurdoccreateline"),_T("curdoccreateline"),CRX_CMD_MODAL,&CRXCurDocCreateLine);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GCurdocInfo"),_T("curdocinfo"),CRX_CMD_MODAL,&CRXCurDocInformation);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GNewDoc"),_T("newdoc"),CRX_CMD_MODAL,&CRXNewDoc);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GOpenDoc"),_T("opendoc"),CRX_CMD_MODAL,&CRXOpenDoc);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GNewDocFile"),_T("newdocfile"),CRX_CMD_MODAL,&CRXNewDocFile);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GOpenDocFile"),_T("opendocfile"),CRX_CMD_MODAL,&CRXOpenDocFile);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GCloseCurDoc"),_T("closecurdoc"),CRX_CMD_MODAL,&CRXCloseCurDoc);

		crxedRegCmds->addCommand(_T("DocManager"),_T("GAllDocInfo"),_T("alldocinfo"),CRX_CMD_MODAL,&CRXAllDocInfo);

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here
			crxedRegCmds->removeGroup(_T("DocManager"));

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCrxDocManagerApp)