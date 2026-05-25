// CrearteEXBEntryPoint.cpp : CCrearteEXBEntryPoint 

#include "stdafx.h"
#include "resource.h"

//-----------------------------------------------------------------------------
#define szRDS _RXST("")

//-----------------------------------------------------------------------------

//
//bool GetCDraftPath(CString &cdraftPath)
//{
//	DWORD dwRet= ::GetModuleFileName(crxedGetAcadWinApp()->m_hInstance,
//		cdraftPath.GetBuffer(_MAX_PATH) , _MAX_PATH);
//	cdraftPath.ReleaseBuffer();
//	if (dwRet == 0)
//	{
//		return false;
//	}
//	else
//	{
//		return true;
//	}
//}



void CRXCreateEXB()
{
	// 创建新的图形数据库，分配内存空间
	CRxDbDatabase*pDb = new CRxDbDatabase(true,false);
	CRxDbBlockTable *pBlkTbl;
	pDb->getSymbolTable(pBlkTbl, CRxDb::kForRead);
	CRxDbBlockTableRecord *pBlkTblRcd;
	pBlkTbl->getAt(ACDB_MODEL_SPACE, pBlkTblRcd,
		CRxDb::kForWrite);
	pBlkTbl->close();
	// 创建两个圆
	CRxDbCircle *pCir1 = new CRxDbCircle(CRxGePoint3d(1,1,1),
		CRxGeVector3d(0,0,1), 1.0);
	CRxDbCircle *pCir2 = new CRxDbCircle(CRxGePoint3d(4,4,4),
		CRxGeVector3d(0,0,1), 2.0);
	pBlkTblRcd->appendAcDbEntity(pCir1);
	pCir1->close();
		pBlkTblRcd->appendAcDbEntity(pCir2);
	pCir2->close();
	pBlkTblRcd->close();
	CString cdraftPath=_T("D:\\");

		// 获得CDRAFT_M.exe的位置
	// 去掉路径最后的"CDRAFT_M.exe"字符串，得到电子图板安装路径
	/*cdraftPath = cdraftPath.Left(cdraftPath.GetLength() - 8);*/

	CString filePath = cdraftPath + _T("test.exb");
	// 使用saveAs成员函数时，必须指定包含exb扩展名的文件名称
	pDb->saveAs(filePath.GetBuffer(0));
	filePath.ReleaseBuffer();
	delete pDb; // pDb不是数据库的常驻对象，必须手工销毁
}

//bool PartialOpenDatabase(CRxDbDatabase*pDb)
//{
//	if (pDb == NULL)
//		return false;
//	// 指定限制窗口的两个角点
//	crx_point pt1, pt2;
//	pt1[X] = 0.0;
//	pt1[Y] = 0.0;
//	pt1[Z] = 0.0;
//	pt2[X] = 100.0;
//	pt2[Y] = 100.0;
//	pt2[Z] = 0.0;
//	// 获得当前视图的方向
//	CRxGeVector3d normal; // 视图法线方向
//	struct resbuf rb;
//	crxedGetVar(_T("VIEWDIR"), &rb);
//	normal[0] = rb.resval.rpoint[0];
//	normal[1] = rb.resval.rpoint[1];
//	normal[2] = rb.resval.rpoint[2];
//	normal.normalize();
//	// 将窗口角点从WCS转换到ECS
//	struct resbuf rbFrom, rbTo;
//	rbFrom.restype = RTSHORT;
//	rbFrom.resval.rint = 0; // WCS
//	rbTo.restype = RT3DPOINT;
//	rbTo.resval.rpoint[0] = normal[0];
//	rbTo.resval.rpoint[1] = normal[1];
//	rbTo.resval.rpoint[2] = normal[2];
//	crxedTrans(pt1, &rbFrom, &rbTo, FALSE, pt1);
//	crxedTrans(pt2, &rbFrom, &rbTo, FALSE, pt2);
//	// 创建空间过滤器
//	CRxGePoint2dArray array;
//	array.append(CRxGePoint2d(pt1[0], pt1[1]));
//	array.append(CRxGePoint2d(pt2[0], pt2[1]));
//
//	CRxDbSpatialFilter spatialFilter;
//
//	spatialFilter.setDefinition(
//		array,
//		normal,
//		pt1[Z],
//		ACDB_INFINITE_XCLIP_DEPTH,
//		-ACDB_INFINITE_XCLIP_DEPTH,
//		CAXA::kTrue);
//	// 创建图层过滤器
//	CRxDbLayerFilter layerFilter;
//	layerFilter.add("Circle");
//	layerFilter.add("Line");
//	// 对图形数据库应用局部加载
//	CDraft::ErrorStatus es;
//	es = pDb->applyPartialOpenFilters(&spatialFilter, &layerFilter);
//	if ((es == CDraft::eOk) && pDb->isPartiallyOpened())
//	{
//		pDb->closeInput();
//		return true;
//	}
//	else
//	{
//
//	 
//			return false;
//	}
//}


//void CRXReadEXB()
//{
//	// 使用kFalse作为构造函数的参数，创建一个空的图形数据库
//	// 这样保证图形数据库仅仅包含读入的内容
//	CRxDbDatabase*pDb = new CRxDbDatabase(CAXA::kFalse);
//	// CRxDbDatabase::readDwgFile()函数可以自动添加dwg扩展名
//	CString cdraftPath;
//	/*GetCDraftPath(cdraftPath);*/
//	// 去掉路径最后的"CDRAFT_M.exe"字符串
//	cdraftPath = cdraftPath.Left(cdraftPath.GetLength() - 8);
//	CString filePath = cdraftPath + "test.exb";
//	pDb->readDwgFile(filePath.GetBuffer(0));
//	filePath.ReleaseBuffer();
//	// 执行局部加载
//	bool bRet = PartialOpenDatabase(pDb);
//	// 打开模型空间块表记录
//	CRxDbBlockTable *pBlkTbl;
//	pDb->getSymbolTable(pBlkTbl, CRxDb::kForRead);
//	CRxDbBlockTableRecord *pBlkTblRcd;
//	pBlkTbl->getAt(ACDB_MODEL_SPACE, pBlkTblRcd,
//		CRxDb::kForRead);
//	pBlkTbl->close();
//	CRxDbBlockTableRecordIterator *pBlkTblRcdItr;
//	pBlkTblRcd->newIterator(pBlkTblRcdItr,true);
//	// 遍历模型空间块表记录，打印所有的图形
//	CRxDbEntity *pEnt;
//	for (; !pBlkTblRcdItr->done();pBlkTblRcdItr->step())
//	{
//		pBlkTblRcdItr->getEntity(pEnt,
//			CRxDb::kForRead);
//		crxutPrintf(_T("类名称: %s\n"),
//			(pEnt->isA())->name());
//		pEnt->close(); // 注意关闭实体
//	}
//	pBlkTblRcd->close();
//	delete pBlkTblRcdItr;
//	delete pDb;
//}

//----- CCrearteEXBEntryPoint
class CCrearteEXBApp:public AcRxArxApp
{
public:
	CCrearteEXBApp():AcRxArxApp()
	{
	}

	virtual AcRx::AppRetCode On_kInitAppMsg(void *pkt) 
	{
		// TODO: Load dependencies here

		// You *must* call On_kInitAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kInitAppMsg(pkt);
		 
		// TODO: Add your initialization code here

		crxedRegCmds->addCommand(_T("CrxEXB"),_T("GCreateEXB"),_T("createexb"),CRX_CMD_MODAL,&CRXCreateEXB);
		/*crxedRegCmds->addCommand(_T("CrxEXB"),_T("GReadEXB"),_T("readexb"),CRX_CMD_MODAL,&CRXCreateEXB);*/

		return (retCode) ;
	}

	virtual AcRx::AppRetCode On_kUnloadAppMsg(void *pkt)
	{
		// TODO: Add your code here

		// You *must* call On_kUnloadAppMsg here
		AcRx::AppRetCode retCode =AcRxArxApp::On_kUnloadAppMsg(pkt);		

		// TODO: Unload dependencies here

			crxedRegCmds->removeGroup(_T("CrxEXB"));

		return (retCode);
	}

	virtual void RegisterServerComponents()
	{

	}
};

IMPLEMENT_ARX_ENTRYPOINT(CCrearteEXBApp)